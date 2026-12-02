using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using IEML.Core.Contracts;
using IEML.Core.Models;
namespace IEML.Core.Services;

/// Vanilla + offline accounts for now. Fabric/Forge/Microsoft are TODO.
/// NOTE: written against CmlLib.Core 4.x API from memory, not compiled yet; adjust if names differ.
public class LaunchService : ILaunchService
{
    readonly IInstanceService _instances;
    readonly IAccountService _accounts;
    readonly JavaService _java = new();
    public LaunchService(IInstanceService instances, IAccountService accounts)
    { _instances = instances; _accounts = accounts; }

    /// 包一層：啟動前的任何錯誤（驗證、下載、載入器安裝）也寫進遊戲日誌，再照常往上丟給 UI 顯示在 Status。
    static string? JoinHost(string? a) => string.IsNullOrWhiteSpace(a) ? null : a.Trim().Split(':')[0];
    static int JoinPort(string? a)
    {
        var parts = a?.Trim().Split(':');
        return parts is { Length: > 1 } && int.TryParse(parts[1], out var p) ? p : 25565;
    }

    public async Task<int> LaunchAsync(Guid instanceId, IProgress<(string Stage, double Percent)>? progress = null, CancellationToken ct = default, Guid? accountIdOverride = null, string? serverOverride = null)
    {
        try { return await LaunchCoreAsync(instanceId, progress, ct, accountIdOverride, serverOverride); }
        catch (OperationCanceledException) { GameLog.Append(Loc.T("LaunchService.001")); throw; }
        catch (Exception ex) { GameLog.Append(Loc.T("LaunchService.002") + ex.Message + " ==="); throw; }
    }

    /// 診斷紀錄（%AppData%\InnovationEasyLauncher\install.log）：每次啟動走了哪條路、前幾個被處理的檔案。
    static void InstallLog(string line)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.Root, "install.log"), $"[{DateTime.Now:MM-dd HH:mm:ss}] {line}\r\n"); } catch { }
    }

    async Task<int> LaunchCoreAsync(Guid instanceId, IProgress<(string Stage, double Percent)>? progress, CancellationToken ct, Guid? accountIdOverride, string? serverOverride)
    {
        var cfg = await _instances.GetAsync(instanceId) ?? throw new InvalidOperationException(Loc.T("Common.096"));
        var accId = accountIdOverride ?? cfg.AccountId;
        if (accId is null) throw new InvalidOperationException(Loc.T("LaunchService.003"));
        progress?.Report((Loc.T("LaunchService.004"), 0));
        MSession session = await _accounts.GetSessionAsync(accId.Value);

        progress?.Report((Loc.T("Common.104"), 0));
        var java = await _java.ResolveAsync(cfg, progress, ct);
        GameLog.Append($"Java {java.Major}（{java.SourceText}）：{java.Path}");

        var path = new MinecraftPath(_instances.GetInstanceDir(cfg.Id));
        var legacy = LegacyInstances.TryGet(cfg.Id, out var le);      // 傳統 .minecraft 目錄的版本
        if (legacy) LegacyInstances.Apply(path, le!.Root);            // 遊戲目錄＝版本資料夾（隔離），函式庫／資源用根目錄的
        else SharedCache.Apply(path, cfg.Loader); // 共用 libraries/assets/runtime（Forge/NeoForge 除外）
        var launcher = new MinecraftLauncher(path);
        int logged = 0;
        launcher.FileProgressChanged += (_, e) =>
        {
            if (++logged <= 40) InstallLog($"  file #{logged}: {e.Name} ({e.ProgressedTasks}/{e.TotalTasks})");
            progress?.Report((Loc.T("Common.082", e.Name), e.TotalTasks == 0 ? 0 : 100.0 * e.ProgressedTasks / e.TotalTasks));
        };

        var opt = new MLaunchOption
        {
            Session = session,
            MaximumRamMb = cfg.MaxMemoryMb,
            JavaPath = java.Path,
            ServerIp = JoinHost(serverOverride ?? cfg.AutoJoinServer),     // 這次指定的伺服器優先於「自動加入」
            ServerPort = JoinPort(serverOverride ?? cfg.AutoJoinServer),
            ExtraJvmArguments = (cfg.ExtraJvmArgs ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => new MArgument(a)).ToArray()
        };

        progress?.Report((Loc.T("LaunchService.005"), 0));
        var versionId = legacy ? le!.VersionId : cfg.McVersion;

        // 「已安裝」標記：上一次完整安裝／驗證成功後寫下。標記還對得上（版本、載入器都沒變）就直接啟動，
        // 不再每次逐檔檢查、重新下載。想強制重新驗證：刪掉實例資料夾裡的 ieml-install.ok，或改版本／載入器。
        var instDir = _instances.GetInstanceDir(cfg.Id);
        var versionsDir = Path.Combine(legacy ? le!.Root : instDir, "versions");
        var fastId = InstallMark.Read(instDir, cfg, versionsDir, legacy ? le!.VersionId : null);
        InstallLog($"{cfg.Name}: dir={instDir} version={versionId} loader={cfg.Loader} {cfg.LoaderVersion} mark={fastId ?? "none"}");
        System.Diagnostics.Process process;
        if (fastId is not null)
        {
            process = await launcher.BuildProcessAsync(fastId, opt, ct);
        }
        else
        {
            if (!legacy && cfg.Loader != LoaderType.Vanilla)      // 傳統目錄的載入器已經裝好了，不重裝
            {
                if (cfg.Loader is LoaderType.Forge or LoaderType.NeoForge)
                {
                    // installers need vanilla (and the bundled Java runtime) present first
                    progress?.Report((Loc.T("LaunchService.006"), 0));
                    await launcher.InstallAsync(cfg.McVersion, ct);
                }
                progress?.Report((Loc.T("Common.105", cfg.Loader), 0));
                var before = cfg.LoaderVersion;
                // 載入器安裝程式也要用選好的 Java；暫時覆蓋 JavaPath，完成後還原，避免把自動選的路徑存進實例設定
                var savedJava = cfg.JavaPath;
                cfg.JavaPath = java.Path;
                try { versionId = await LoaderService.EnsureInstalledAsync(cfg, _instances.GetInstanceDir(cfg.Id), progress, ct); }
                finally { cfg.JavaPath = savedJava; }
                if (before != cfg.LoaderVersion) await _instances.SaveAsync(cfg);
            }
            process = await launcher.InstallAndBuildProcessAsync(versionId, opt, ct);
            InstallMark.Write(instDir, versionId, cfg);
        }
        GameLog.SetContext(instDir);                            // 崩潰分析要知道這次遊戲的資料夾
        GameLog.Start(process, cfg.Name, session.AccessToken); // 轉向輸出並啟動（取代 process.Start()）
        progress?.Report((Loc.T("Common.075"), 100));
        return process.Id;
    }
}
