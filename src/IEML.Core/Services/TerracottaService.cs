using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace IEML.Core.Services;

public record TerracottaProfile(string Name, string Kind);

/// Terracotta /state 的一筆回應。State：waiting / host-scanning / host-starting / host-ok /
/// guest-connecting / guest-starting / guest-ok / exception / stopped（程式自己加的，代表連不上陶瓦行程）
public record TerracottaState(string State, int Index, string? Room, string? Url, string? Difficulty, int? ExceptionType, IReadOnlyList<TerracottaProfile> Profiles);

/// 陶瓦聯機（Terracotta，© burningtnt，AGPL-3.0-or-later，附 AGPL 例外條款）整合。
/// 依官方 HTTP API 文件（v0.4.2）：本程式只下載「未修改的官方執行檔」並當成獨立行程啟動，透過本機 HTTP API 互動，
/// 不連結進本程式；依例外條款，介面上必須明顯標示陶瓦聯機的版權資訊（TerracottaPage 已標示，請勿移除）。
/// 好處：房間碼（U/XXXX-XXXX-XXXX-XXXX）與 HMCL、PCL-CE 等互通。未編譯、未實測。
public sealed class TerracottaService
{
    static readonly HttpClient Dl = CreateDl();
    static HttpClient CreateDl()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("InnovationEasyLauncher/0.1");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static string Dir => Path.Combine(AppPaths.Tools, "terracotta");
    static string PortFile => Path.Combine(Dir, "port.json");

    HttpClient? _api;
    Process? _proc;
    CancellationTokenSource? _poll;
    int _maxIndex = -1;

    public event Action<TerracottaState>? StateChanged;
    public event Action<string>? StatusChanged;       // 下載、啟動等進度文字
    public TerracottaState? Current { get; private set; }
    public bool IsRunning => _api is not null && _poll is { IsCancellationRequested: false };

    void Report(string s) => StatusChanged?.Invoke(s);

    // ---------- 房間碼 ----------
    public static bool IsValidRoomCode(string? s) => !string.IsNullOrWhiteSpace(s) && Regex.IsMatch(s.Trim(), @"^U/[A-Za-z0-9]{4}(-[A-Za-z0-9]{4}){3}$");

    // ---------- 啟動 / 停止 ----------

    public async Task EnsureStartedAsync(CancellationToken ct = default)
    {
        if (IsRunning) return;
        CleanupStale();   // 上一次的陶瓦異常結束（stopped）時，先清掉殘留的連線、輪詢與行程
        var exe = FindExe() ?? InstallBundled() ?? await DownloadAsync(ct);

        Directory.CreateDirectory(Dir);
        if (File.Exists(PortFile)) File.Delete(PortFile);
        Report(Loc.T("TerracottaService.001"));
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add("--hmcl"); psi.ArgumentList.Add(PortFile);   // 用 ArgumentList，不拼字串
        _proc = Process.Start(psi);

        // 官方文件：就緒後會把 {"port": N} 寫進指定檔案（Windows 下最久等 8 秒）
        int port = 0;
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromSeconds(15))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(PortFile))
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(PortFile, ct));
                    if (doc.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out port) && port > 0) break;
                }
            }
            catch (JsonException) { /* 檔案可能寫到一半，下一輪再讀 */ }
            catch (IOException) { }
            await Task.Delay(150, ct);
        }
        if (port <= 0) throw new InvalidOperationException(Loc.T("TerracottaService.002"));

        _api = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(5) };
        _maxIndex = -1;
        _poll = new CancellationTokenSource();
        _ = Task.Run(() => PollAsync(_poll.Token));
        Report(Loc.T("TerracottaService.003"));
    }

    /// 清掉舊的 HTTP 連線、輪詢與行程（不呼叫 API，因為這時陶瓦多半已經不在了）。
    void CleanupStale()
    {
        try { _poll?.Cancel(); } catch { }
        _poll?.Dispose(); _poll = null;
        _api?.Dispose(); _api = null;
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
        _proc?.Dispose(); _proc = null;
    }

    async Task PollAsync(CancellationToken ct)
    {
        int fails = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var json = await _api!.GetStringAsync("/state", ct);
                fails = 0;
                var st = Parse(json);
                if (st is not null && st.Index > _maxIndex)   // 官方建議：只處理 index 變大的回應
                {
                    _maxIndex = st.Index;
                    Current = st;
                    StateChanged?.Invoke(st);
                }
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                // 官方建議：連續失敗 5 次可視為陶瓦行程已結束
                if (++fails >= 5)
                {
                    var dead = new TerracottaState("stopped", _maxIndex + 1, null, null, null, null, Array.Empty<TerracottaProfile>());
                    _maxIndex = dead.Index; Current = dead; StateChanged?.Invoke(dead);
                    _poll?.Cancel();
                    return;
                }
            }
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { return; }
        }
    }

    static TerracottaState? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int index = r.TryGetProperty("index", out var i) && i.TryGetInt32(out var iv) ? iv : 0;
            int? type = r.TryGetProperty("type", out var t) && t.TryGetInt32(out var tv) ? tv : null;
            var profiles = new List<TerracottaProfile>();
            if (r.TryGetProperty("profiles", out var ps) && ps.ValueKind == JsonValueKind.Array)
                foreach (var p in ps.EnumerateArray())
                    profiles.Add(new TerracottaProfile(
                        p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        p.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : ""));
            return new TerracottaState(S("state") ?? "waiting", index, S("room"), S("url"), S("difficulty"), type, profiles);
        }
        catch { return null; }
    }

    // ---------- 控制 ----------

    static string Q(string? v) => Uri.EscapeDataString(v ?? "");

    /// 以房主身份開房。房主需先進入世界並對區域網路開放，陶瓦會自動掃描。
    public async Task StartHostAsync(string? player, CancellationToken ct = default)
    {
        await EnsureStartedAsync(ct);
        using var res = await _api!.GetAsync($"/state/scanning?player={Q(player)}", ct);
        res.EnsureSuccessStatusCode();
    }

    /// 以加入方身份加入房間。邀請碼格式錯誤時回傳 400。
    public async Task StartGuestAsync(string room, string? player, CancellationToken ct = default)
    {
        room = room.Trim();
        if (!IsValidRoomCode(room)) throw new ArgumentException(Loc.T("TerracottaService.004"));
        await EnsureStartedAsync(ct);
        using var res = await _api!.GetAsync($"/state/guesting?room={Q(room)}&player={Q(player)}", ct);
        if ((int)res.StatusCode == 400) throw new InvalidOperationException(Loc.T("TerracottaService.005"));
        res.EnsureSuccessStatusCode();
    }

    /// 回到待機（離開房間、清掉異常狀態）。
    public async Task ResetAsync(CancellationToken ct = default)
    {
        if (_api is null) return;
        using var res = await _api.GetAsync("/state/ide", ct);
        res.EnsureSuccessStatusCode();
    }

    /// 結束陶瓦行程（啟動器關閉時呼叫）。
    public async Task StopAsync()
    {
        _poll?.Cancel();
        try
        {
            if (_api is not null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var _ = await _api.GetAsync("/panic?peaceful=true", cts.Token);
            }
        }
        catch { }
        _api?.Dispose(); _api = null;
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
        _proc = null; Current = null;
    }

    public void StopBlocking() { try { StopAsync().Wait(TimeSpan.FromSeconds(4)); } catch { } }

    // ---------- 下載（未修改的官方執行檔） ----------

    static string? FindExe()
    {
        if (!Directory.Exists(Dir)) return null;
        return Directory.EnumerateFiles(Dir, "*.exe", SearchOption.AllDirectories)
            .FirstOrDefault(f => Path.GetFileName(f).StartsWith("terracotta", StringComparison.OrdinalIgnoreCase));
    }

    /// 安裝包內附的官方陶瓦（未修改，在輸出資料夾的 third_party\terracotta\）：複製到 tools\terracotta 再用，
    /// 這樣更新啟動器不會動到執行中的檔案，也不用上網。只附 x64 版，ARM 電腦會走下載。
    string? InstallBundled()
    {
        try
        {
            if (RuntimeInformation.OSArchitecture != Architecture.X64) return null;
            var src = Path.Combine(AppContext.BaseDirectory, "third_party", "terracotta");
            if (!Directory.Exists(src)) return null;
            Report(Loc.T("TerracottaService.006"));
            Directory.CreateDirectory(Dir);
            foreach (var f in Directory.EnumerateFiles(src))
                File.Copy(f, Path.Combine(Dir, Path.GetFileName(f)), overwrite: true);
            return FindExe();
        }
        catch { return null; }   // 複製失敗就退回網路下載
    }

    // Release 附件檔名（v0.4.2 實際看過）：terracotta-0.4.2-windows-x86_64-pkg.tar.gz／-windows-arm64-pkg.tar.gz，
    // 另有 android／linux／macos／freebsd 等其他平台。所以用「檔名含 windows 與架構」去挑，接受 .tar.gz、.zip、.exe。
    // 找不到或格式不認得時會提示使用者手動把官方 Windows 版放進資料夾。
    async Task<string> DownloadAsync(CancellationToken ct)
    {
        Report(Loc.T("TerracottaService.007"));
        using var res = await Dl.GetAsync("https://api.github.com/repos/burningtnt/Terracotta/releases/latest", ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));

        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? new[] { "arm64", "aarch64" } : new[] { "x86_64", "x64", "amd64" };
        string? url = null, name = null, digest = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var n = a.GetProperty("name").GetString() ?? "";
            var l = n.ToLowerInvariant();
            if (!l.Contains("windows") || l.Contains("android") || !arch.Any(l.Contains)) continue;
            if (!(l.EndsWith(".tar.gz") || l.EndsWith(".zip") || l.EndsWith(".exe"))) continue;
            url = a.GetProperty("browser_download_url").GetString(); name = n;
            if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String) digest = d.GetString();
            break;
        }
        if (url is null || name is null)
            throw new InvalidOperationException(Loc.T("TerracottaService.008", Dir));

        Directory.CreateDirectory(Dir);
        var tmp = Path.Combine(Dir, "download.tmp");
        try
        {
            await using (var net = await Dl.GetStreamAsync(url, ct))
            await using (var fs = File.Create(tmp))
                await net.CopyToAsync(fs, ct);

            if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                await using var fs = File.OpenRead(tmp);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!hash.Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(Loc.T("TerracottaService.009"));
            }

            if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) ExtractTarGz(tmp, Dir);
            else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ZipFile.ExtractToDirectory(tmp, Dir, overwriteFiles: true);
            else File.Copy(tmp, Path.Combine(Dir, "terracotta.exe"), overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }

        return FindExe() ?? throw new InvalidOperationException(Loc.T("TerracottaService.010", Dir));
    }

    /// 解 .tar.gz：只收一般檔案（不建符號連結）、保留相對路徑（exe 旁的 DLL 要在同一層）、擋路徑穿越與過大的檔。
    static void ExtractTarGz(string archive, string destDir)
    {
        var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long total = 0;
        using var fs = File.OpenRead(archive);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        TarEntry? e;
        while ((e = tar.GetNextEntry()) is not null)
        {
            if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || e.DataStream is null) continue;
            var rel = e.Name.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(destDir, rel));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("TerracottaService.011"));
            total += e.Length;
            if (total > 200L * 1024 * 1024) throw new InvalidDataException(Loc.T("TerracottaService.012"));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var o = File.Create(full);
            e.DataStream.CopyTo(o);
        }
    }
}
