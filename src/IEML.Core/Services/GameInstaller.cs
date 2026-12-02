using CmlLib.Core;
using IEML.Core.Contracts;
using IEML.Core.Models;
namespace IEML.Core.Services;

/// 建立實例後「預先安裝」：下載原版遊戲檔案、安裝載入器、補齊載入器所需檔案，讓第一次啟動不用再等。
/// 邏輯和 LaunchService 的安裝部分相同，但不需要帳號、也不會啟動遊戲。
public class GameInstaller
{
    readonly IInstanceService _instances;
    readonly JavaService _java = new();
    public GameInstaller(IInstanceService instances) => _instances = instances;

    public async Task<string> PrepareAsync(Guid instanceId, IProgress<(string Stage, double Percent)>? progress = null, CancellationToken ct = default)
    {
        var cfg = await _instances.GetAsync(instanceId) ?? throw new InvalidOperationException(Loc.T("Common.096"));
        if (LegacyInstances.TryGet(cfg.Id, out var legacyEntry)) { progress?.Report((Loc.T("Common.097"), 100)); return legacyEntry.VersionId; }   // 傳統目錄的版本已經存在，不需要預先安裝

        progress?.Report((Loc.T("Common.104"), 0));
        var java = await _java.ResolveAsync(cfg, progress, ct);

        var dir = _instances.GetInstanceDir(cfg.Id);
        var path = new MinecraftPath(dir);
        SharedCache.Apply(path, cfg.Loader); // 共用 libraries／assets／runtime（Forge／NeoForge 除外），與啟動時一致
        var launcher = new MinecraftLauncher(path);
        launcher.FileProgressChanged += (_, e) =>
            progress?.Report((Loc.T("Common.082", e.Name), e.TotalTasks == 0 ? 0 : 100.0 * e.ProgressedTasks / e.TotalTasks));

        progress?.Report((Loc.T("GameInstaller.001"), 0));
        await launcher.InstallAsync(cfg.McVersion, ct); // Forge／NeoForge 的安裝程式需要先有原版

        string versionId = cfg.McVersion;
        if (cfg.Loader != LoaderType.Vanilla)
        {
            progress?.Report((Loc.T("Common.105", cfg.Loader), 0));
            var before = cfg.LoaderVersion;
            var savedJava = cfg.JavaPath;
            cfg.JavaPath = java.Path; // 載入器安裝程式也要用選好的 Java；完成後還原，避免把自動選的路徑存進實例設定
            try { versionId = await LoaderService.EnsureInstalledAsync(cfg, dir, progress, ct); }
            finally { cfg.JavaPath = savedJava; }
            if (before != cfg.LoaderVersion) await _instances.SaveAsync(cfg);

            progress?.Report((Loc.T("GameInstaller.002", cfg.Loader), 0));
            await launcher.InstallAsync(versionId, ct);
        }
        InstallMark.Write(dir, versionId, cfg);   // 之後啟動直接用，不再重新檢查
        progress?.Report((Loc.T("Common.097"), 100));
        return versionId;
    }

    /// 修復：清掉「已安裝」標記，重新檢查並補齊遊戲檔案（原版、載入器、函式庫、資源）。不會動 mods／saves／設定。
    public async Task RepairAsync(Guid instanceId, IProgress<(string Stage, double Percent)>? progress = null, CancellationToken ct = default)
    {
        var cfg = await _instances.GetAsync(instanceId) ?? throw new InvalidOperationException(Loc.T("Common.096"));
        var dir = _instances.GetInstanceDir(cfg.Id);
        InstallMark.Clear(dir);
        if (LegacyInstances.TryGet(cfg.Id, out var le))
        {
            // 傳統目錄：版本本身已存在，只重新檢查缺的檔案（函式庫／資源用根目錄的）
            var path = new MinecraftPath(dir);
            LegacyInstances.Apply(path, le.Root);
            var launcher = new MinecraftLauncher(path);
            launcher.FileProgressChanged += (_, e) =>
                progress?.Report((Loc.T("Common.082", e.Name), e.TotalTasks == 0 ? 0 : 100.0 * e.ProgressedTasks / e.TotalTasks));
            progress?.Report((Loc.T("GameInstaller.001"), 0));
            await launcher.InstallAsync(le.VersionId, ct);
            InstallMark.Write(dir, le.VersionId, cfg);
            progress?.Report((Loc.T("Common.097"), 100));
            return;
        }
        await PrepareAsync(instanceId, progress, ct);
    }
}
