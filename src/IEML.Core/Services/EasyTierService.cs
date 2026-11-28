using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IEML.Core.Contracts;
namespace IEML.Core.Services;

/// EasyTier 連線房間。
/// - 第一次使用時從 GitHub Releases 下載 easytier-core 到 tools\easytier\
/// - 建立虛擬網卡需要管理員權限：以 UAC (runas) 啟動一支 PowerShell 監看腳本，由它啟動 easytier-core
///   （未提升權限的程式無法結束已提升權限的行程，所以停止／離開時靠「停止旗標檔」與「父行程 PID 監看」）
/// - 虛擬 IP 透過 easytier-cli（不需管理員）查詢
public sealed class EasyTierService : IEasyTierService
{
    /// 官方公共節點（出自 EasyTier 官方文件）。官方也提醒預設節點壓力大、常有延遲高或連不上的情況，
    /// 所以啟動時會先檢測、挑可連的用；也可以在「自訂節點」加入自己或社群的節點。
    public static readonly string[] DefaultPeers =
    {
        "tcp://public.easytier.cn:11010",
        "tcp://public.easytier.top:11010",
    };
    public const string DefaultPeer = "tcp://public.easytier.cn:11010";

    static bool IsValidPeer(string? p) => !string.IsNullOrWhiteSpace(p) && Regex.IsMatch(p, @"^(tcp|udp|ws|wss|wg|quic)://[A-Za-z0-9.\-:\[\]]+$");
    string _lastProbe = "";

    static readonly HttpClient Http = CreateHttp();
    static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("InnovationEasyLauncher/0.1");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static string Dir => Path.Combine(AppPaths.Tools, "easytier");
    static string ScriptPath => Path.Combine(Dir, "easytier-run.ps1");
    static string ArgsPath => Path.Combine(Dir, "room.args");
    static string StopPath => Path.Combine(Dir, "stop.flag");

    Process? _wrapper;
    string? _cli;
    string? _rpc;
    bool _running;

    /// 狀態文字（下載中、等待授權…），事件可能在任何執行緒觸發，UI 端請自行切回 UI 執行緒。
    public event Action<string>? StatusChanged;
    public EasyTierRoom? CurrentRoom { get; private set; }
    public string? VirtualIp { get; private set; }
    public bool IsRunning => _running && !WrapperExited();

    void Report(string s) => StatusChanged?.Invoke(s);

    bool WrapperExited()
    {
        try { return _wrapper is null || _wrapper.HasExited; }
        catch { return false; } // 提升權限的行程可能查不到狀態，視為仍在執行
    }

    // ---------- 房號 ----------

    const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
    static string Rand(int n)
    {
        var sb = new StringBuilder(n);
        for (int i = 0; i < n; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        return sb.ToString();
    }

    public EasyTierRoom CreateRoom() => new("ieml-" + Rand(8), Rand(12), null);

    /// 邀請碼格式：房號:密碼，連上之後會多帶一段「|節點」（房主實際使用的節點，朋友優先連同一個）。
    public static string ToInviteCode(EasyTierRoom r)
    {
        var peer = r.PeerUrl?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return IsValidPeer(peer) ? $"{r.NetworkName}:{r.Secret}|{peer}" : $"{r.NetworkName}:{r.Secret}";
    }

    // ---------- 自訂節點 ----------
    static string PeersPath => Path.Combine(Dir, "peers.txt");

    /// 使用者自訂的節點（tools\easytier\peers.txt，每行一個；# 開頭為註解）。
    public List<string> LoadCustomPeers()
    {
        try
        {
            if (!File.Exists(PeersPath)) return new();
            return File.ReadAllLines(PeersPath, Encoding.UTF8).Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#') && IsValidPeer(l)).Distinct().Take(8).ToList();
        }
        catch { return new(); }
    }

    /// 儲存自訂節點，回傳 (有效數量, 被忽略的行數)。
    public (int Saved, int Ignored) SaveCustomPeers(IEnumerable<string> lines)
    {
        var all = lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        var ok = all.Where(IsValidPeer).Distinct().Take(8).ToList();
        Directory.CreateDirectory(Dir);
        File.WriteAllLines(PeersPath, ok, new UTF8Encoding(false));
        return (ok.Count, all.Count - ok.Count);
    }

    // ---------- 節點檢測 ----------
    record Probe(string Peer, bool Ok, int Ms, string? Note);

    static async Task<Probe> ProbeAsync(string peer, CancellationToken ct)
    {
        Uri uri;
        try { uri = new Uri(peer); } catch { return new(peer, false, 0, Loc.T("EasyTierService.001")); }
        if (uri.Scheme is not ("tcp" or "ws" or "wss")) return new(peer, true, 9999, Loc.T("EasyTierService.002"));
        var port = uri.Port > 0 ? uri.Port : 11010;
        var sw = Stopwatch.StartNew();
        using var c = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));
        try { await c.ConnectAsync(uri.Host, port, cts.Token); return new(peer, true, (int)sw.ElapsedMilliseconds, null); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(peer, false, 0, Loc.T("EasyTierService.003")); }
        catch (SocketException se) { return new(peer, false, 0, se.SocketErrorCode.ToString()); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(peer, false, 0, ex.Message); }
    }

    static string Summarize(IEnumerable<Probe> probes) => string.Join("\n", probes.Select(p =>
        p.Ok ? (p.Note is null ? $"✔ {p.Peer}　{p.Ms} ms" : $"？ {p.Peer}　{p.Note}") : $"✘ {p.Peer}　{p.Note}"));

    List<string> Candidates(string? invitedPeers, out List<string> invited)
    {
        invited = new();
        foreach (var p in (invitedPeers ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IsValidPeer(p)) throw new ArgumentException(Loc.T("EasyTierService.004"));
            invited.Add(p);
        }
        return invited.Concat(LoadCustomPeers()).Concat(DefaultPeers).Distinct().ToList();
    }

    /// 測試目前會用到的節點（自訂＋預設）能不能連上，回傳逐行結果。
    public async Task<string> TestPeersAsync(CancellationToken ct = default)
    {
        var list = Candidates(null, out _);
        return Summarize(await Task.WhenAll(list.Select(p => ProbeAsync(p, ct))));
    }

    public static bool TryParseInviteCode(string? text, out EasyTierRoom room)
    {
        room = null!;
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return false;
        var i = t.IndexOf(':');
        if (i <= 0 || i >= t.Length - 1) return false;
        string? invitedPeer = null;
        var bar = t.IndexOf('|');
        if (bar >= 0)
        {
            invitedPeer = t[(bar + 1)..].Trim();
            t = t[..bar].Trim();
            if (!IsValidPeer(invitedPeer)) return false;
            i = t.IndexOf(':');
            if (i <= 0 || i >= t.Length - 1) return false;
        }
        var name = t[..i].Trim();
        var secret = t[(i + 1)..].Trim();
        // 只允許英數、底線、減號：這些值會放進行程參數，不接受其他字元
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_-]{1,64}$") || !Regex.IsMatch(secret, @"^[A-Za-z0-9_-]{1,64}$")) return false;
        room = new EasyTierRoom(name, secret, invitedPeer);
        return true;
    }

    // ---------- 啟動 / 停止 ----------

    public async Task<string> StartAsync(EasyTierRoom room, CancellationToken ct = default)
    {
        if (IsRunning) throw new InvalidOperationException(Loc.T("EasyTierService.005"));
        if (!Regex.IsMatch(room.NetworkName, @"^[A-Za-z0-9_-]{1,64}$") || !Regex.IsMatch(room.Secret, @"^[A-Za-z0-9_-]{1,64}$"))
            throw new ArgumentException(Loc.T("EasyTierService.006"));
        // 先檢測節點：邀請碼指定的節點維持第一順位（朋友要連到房主同一個），其餘依延遲排序，最多同時連 3 個。
        Report(Loc.T("EasyTierService.007"));
        var candidates = Candidates(room.PeerUrl, out var invited);
        var probes = await Task.WhenAll(candidates.Select(p => ProbeAsync(p, ct)));
        _lastProbe = Summarize(probes);
        var okList = probes.Where(x => x.Ok).ToList();
        List<string> chosen;
        if (okList.Count > 0)
            chosen = okList.Where(x => invited.Contains(x.Peer)).Select(x => x.Peer)
                .Concat(okList.Where(x => !invited.Contains(x.Peer)).OrderBy(x => x.Ms).Select(x => x.Peer))
                .Take(3).ToList();
        else
        {
            chosen = candidates.Take(3).ToList();
            Report(Loc.T("EasyTierService.008"));
        }
        room = room with { PeerUrl = string.Join(",", chosen) };

        var (core, cli) = await EnsureBinariesAsync(ct);
        _cli = cli;

        var port = FreePort();
        _rpc = $"127.0.0.1:{port}";

        Directory.CreateDirectory(Dir);
        await File.WriteAllTextAsync(ScriptPath, RunScript, new UTF8Encoding(true), ct);
        // 參數檔：每行一個參數；腳本讀完立刻刪除，避免密碼留在磁碟上。
        await File.WriteAllLinesAsync(ArgsPath, new[]
        {
            "--network-name", room.NetworkName,
            "--network-secret", room.Secret,
            "--rpc-portal", _rpc,
            "--dhcp",
        }.Concat(chosen.SelectMany(p => new[] { "--peers", p })).ToArray(), ct);
        if (File.Exists(StopPath)) File.Delete(StopPath);

        Report(Loc.T("EasyTierService.009"));
        // 以管理員身分執行的指令列：要放進引號的路徑不得含引號或換行（Windows 路徑本來就不會有，這裡再擋一次）
        foreach (var v in new[] { ScriptPath, core, ArgsPath, StopPath })
            if (v.Contains('"') || v.Contains('\n') || v.Contains('\r')) throw new InvalidOperationException(Loc.T("EasyTierService.010"));
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{ScriptPath}\" " +
                        $"-Core \"{core}\" -ArgsFile \"{ArgsPath}\" -StopFile \"{StopPath}\" -ParentPid {Environment.ProcessId}",
        };
        try { _wrapper = Process.Start(psi); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            TryDelete(ArgsPath);
            throw new InvalidOperationException(Loc.T("EasyTierService.011"));
        }
        _running = true;
        CurrentRoom = room;

        try
        {
            Report(Loc.T("EasyTierService.012"));
            var started = DateTime.UtcNow;
            string? ip = null;
            while (DateTime.UtcNow - started < TimeSpan.FromSeconds(60))
            {
                ct.ThrowIfCancellationRequested();
                if (WrapperExited()) throw new InvalidOperationException(Loc.T("EasyTierService.013"));
                var allowNoCidr = DateTime.UtcNow - started > TimeSpan.FromSeconds(15);
                ip = await TryGetIpAsync(allowNoCidr, ct);
                if (ip is not null) break;
                await Task.Delay(1000, ct);
            }
            if (ip is null) throw new TimeoutException(Loc.T("EasyTierService.014") + _lastProbe +
                Loc.T("EasyTierService.015"));
            VirtualIp = ip;
            Report(Loc.T("EasyTierService.016", ip));
            return ip;
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        var w = _wrapper;
        try { Directory.CreateDirectory(Dir); File.WriteAllText(StopPath, "stop"); } catch { }
        if (w is not null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await w.WaitForExitAsync(cts.Token);
            }
            catch { /* 逾時或查詢失敗：腳本也會因旗標檔／父行程消失而自行收尾 */ }
        }
        _wrapper = null;
        _running = false;
        CurrentRoom = null;
        VirtualIp = null;
        TryDelete(ArgsPath);
        Report(Loc.T("EasyTierService.017"));
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        try { return ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    // ---------- 虛擬 IP ----------

    async Task<string?> TryGetIpAsync(bool allowNoCidr, CancellationToken ct)
    {
        if (_cli is null || _rpc is null) return null;
        try
        {
            var psi = new ProcessStartInfo(_cli)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--rpc-portal"); psi.ArgumentList.Add(_rpc); psi.ArgumentList.Add("node");
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); return null; }
            return ParseIp(await outTask, allowNoCidr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    // 未實測：easytier-cli node 的輸出格式要以實際版本為準。
    // 先找帶 /遮罩 的私有位址（例如 10.126.126.2/24），逾時後放寬為任何私有位址。
    // 排除 tcp://x.x.x.x:port 這類監聽位址（前面是 / 或 . 、後面是 :）。
    static string? ParseIp(string text, bool allowNoCidr)
    {
        var re = new Regex(@"(?<![\d./])(\d{1,3}(?:\.\d{1,3}){3})(?:/(\d{1,2}))?(?![\d.:])");
        string? fallback = null;
        foreach (Match m in re.Matches(text))
        {
            var ip = m.Groups[1].Value;
            if (ip.StartsWith("0.") || ip.StartsWith("127.") || ip.StartsWith("169.254.") || !IsPrivate(ip)) continue;
            if (m.Groups[2].Success) return ip;
            fallback ??= ip;
        }
        return allowNoCidr ? fallback : null;
    }

    static bool IsPrivate(string ip)
    {
        var p = ip.Split('.');
        if (p.Length != 4 || !int.TryParse(p[0], out var a) || !int.TryParse(p[1], out var b)) return false;
        return a == 10 || (a == 172 && b is >= 16 and <= 31) || (a == 192 && b == 168) || (a == 100 && b is >= 64 and <= 127);
    }

    // ---------- 下載 easytier-core ----------

    async Task<(string Core, string Cli)> EnsureBinariesAsync(CancellationToken ct)
    {
        var found = Find();
        if (found is not null) return found.Value;

        Report(Loc.T("EasyTierService.018"));
        using var res = await Http.GetAsync("https://api.github.com/repos/EasyTier/EasyTier/releases/latest", ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));

        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";
        string? url = null, digest = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.StartsWith("easytier-windows-", StringComparison.OrdinalIgnoreCase)
                && name.Contains(arch, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                url = a.GetProperty("browser_download_url").GetString();
                if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String) digest = d.GetString();
                break;
            }
        }
        if (url is null) throw new InvalidOperationException(Loc.T("EasyTierService.019", arch, Dir));

        Directory.CreateDirectory(Dir);
        var zip = Path.Combine(Dir, "easytier-download.zip");
        try
        {
            await using (var net = await Http.GetStreamAsync(url, ct))
            await using (var fs = File.Create(zip))
                await net.CopyToAsync(fs, ct);

            // GitHub 新版 API 會附 sha256 digest（"sha256:xxxx"），有的話就驗證
            if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                await using var fs = File.OpenRead(zip);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!hash.Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(Loc.T("EasyTierService.020"));
            }

            Report(Loc.T("EasyTierService.021"));
            ZipFile.ExtractToDirectory(zip, Dir, overwriteFiles: true);
        }
        finally { TryDelete(zip); }

        return Find() ?? throw new InvalidOperationException(Loc.T("EasyTierService.022"));
    }

    static (string Core, string Cli)? Find()
    {
        if (!Directory.Exists(Dir)) return null;
        var core = Directory.EnumerateFiles(Dir, "easytier-core.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (core is null) return null;
        var cli = Path.Combine(Path.GetDirectoryName(core)!, "easytier-cli.exe");
        return File.Exists(cli) ? (core, cli) : null;
    }

    // ---------- 以管理員權限執行的監看腳本 ----------
    // 啟動 easytier-core；旗標檔出現或啟動器（父行程）消失時，結束 easytier-core。
    const string RunScript = @"param([string]$Core, [string]$ArgsFile, [string]$StopFile, [int]$ParentPid)
$ErrorActionPreference = 'Stop'
$list = @(Get-Content -LiteralPath $ArgsFile -Encoding UTF8)
Remove-Item -LiteralPath $ArgsFile -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $StopFile) { Remove-Item -LiteralPath $StopFile -Force }
$p = Start-Process -FilePath $Core -ArgumentList $list -WorkingDirectory (Split-Path -Parent $Core) -WindowStyle Hidden -PassThru
while (-not $p.HasExited) {
    if (Test-Path -LiteralPath $StopFile) { break }
    if (-not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
";
}
