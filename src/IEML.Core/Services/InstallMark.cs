using IEML.Core.Models;
namespace IEML.Core.Services;

/// 「已安裝」標記（實例資料夾裡的 ieml-install.ok）：完整安裝／驗證成功後寫下「版本id|MC版本|載入器|載入器版本」。
/// 啟動時標記還對得上（版本、載入器都沒變），而且版本 json 還在，就直接啟動，不再逐檔檢查、重新下載。
/// 刪掉標記（或按實例設置的「修復實例」）會重新驗證。
public static class InstallMark
{
    public static string FileOf(string instanceDir) => Path.Combine(instanceDir, "ieml-install.ok");

    /// 標記有效就回傳版本 id，否則 null。requiredId：傳統目錄的版本必須就是這個 id。
    public static string? Read(string instanceDir, InstanceConfig cfg, string versionsDir, string? requiredId)
    {
        try
        {
            var f = FileOf(instanceDir);
            if (!File.Exists(f)) return null;
            var p = File.ReadAllText(f).Trim().Split('|');
            if (p.Length != 4 || p[0].Length == 0) return null;
            if (p[1] != cfg.McVersion || p[2] != cfg.Loader.ToString() || p[3] != (cfg.LoaderVersion ?? "")) return null;
            if (requiredId is not null && p[0] != requiredId) return null;
            return File.Exists(Path.Combine(versionsDir, p[0], p[0] + ".json")) ? p[0] : null;
        }
        catch { return null; }
    }

    public static void Write(string instanceDir, string versionId, InstanceConfig cfg)
    {
        try { File.WriteAllText(FileOf(instanceDir), $"{versionId}|{cfg.McVersion}|{cfg.Loader}|{cfg.LoaderVersion ?? ""}"); } catch { }
    }

    public static void Clear(string instanceDir)
    {
        try { var f = FileOf(instanceDir); if (File.Exists(f)) File.Delete(f); } catch { }
    }
}
