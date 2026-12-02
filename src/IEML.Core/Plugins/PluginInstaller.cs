using System.IO.Compression;
using System.Text.Json;
using IEML.Core.Services;
namespace IEML.Core.Plugins;

/// 插件 zip 匯入。zip 內要有 plugin.json（在根目錄，或只包一層資料夾）。
/// 安全：擋 zip-slip（路徑跳出）、限制檔案數量與解壓後大小、先解到暫存資料夾驗證完才換進插件資料夾、
/// 更新時保留舊版備份直到新版就位。匯入不會授權任何權限，也不會執行任何程式。
public static class PluginInstaller
{
    public sealed record Result(bool Ok, string Message, string? Id = null, bool Updated = false, bool DataOnly = false);

    const int MaxEntries = 500;
    const long MaxTotalBytes = 50L * 1024 * 1024;
    const long MaxFileBytes = 20L * 1024 * 1024;
    const long MaxManifestBytes = 64 * 1024;

    static string TempRoot => Path.Combine(AppPaths.Root, "plugin-tmp");

    public static Result InstallFromZip(string zipPath)
    {
        string? tmp = null;
        try
        {
            if (!File.Exists(zipPath)) return new(false, Loc.T("PluginInstaller.001"));
            using var zip = ZipFile.OpenRead(zipPath);

            // 1) 找 plugin.json：根目錄優先，其次是「單一資料夾/plugin.json」
            var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
            if (files.Count == 0 || files.Count > MaxEntries) return new(false, Loc.T("PluginInstaller.002", MaxEntries));
            var mfEntry = files.Where(e => IsManifest(e.FullName)).OrderBy(e => e.FullName.Count(c => c == '/' || c == '\\')).FirstOrDefault();
            if (mfEntry is null) return new(false, Loc.T("PluginInstaller.003"));
            if (mfEntry.Length > MaxManifestBytes) return new(false, Loc.T("PluginModel.026"));
            var prefix = mfEntry.FullName.Replace('\\', '/');
            prefix = prefix.Substring(0, prefix.Length - "plugin.json".Length);   // "" 或 "folder/"

            // 2) 讀並驗證 manifest
            PluginManifest m;
            using (var rs = mfEntry.Open())
            using (var sr = new StreamReader(rs))
                m = JsonSerializer.Deserialize<PluginManifest>(sr.ReadToEnd(), PluginStore.Opt) ?? throw new InvalidDataException(Loc.T("PluginModel.027"));
            var err = m.Validate();
            if (err is not null) return new(false, err);

            // 3) 解到暫存資料夾（只收 prefix 底下的檔案），逐檔檢查路徑與大小
            Directory.CreateDirectory(TempRoot);
            tmp = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            var tmpFull = Path.GetFullPath(tmp) + Path.DirectorySeparatorChar;
            long total = 0;
            foreach (var e in files)
            {
                var name = e.FullName.Replace('\\', '/');
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rel = name.Substring(prefix.Length);
                if (rel.Length == 0 || rel.StartsWith("/") || rel.Contains(':') || rel.Split('/').Any(p => p == ".." || p == ".")) return new(false, Loc.T("PluginInstaller.004", e.FullName));
                if (e.Length > MaxFileBytes || (total += e.Length) > MaxTotalBytes) return new(false, Loc.T("PluginInstaller.005"));
                var dest = Path.GetFullPath(Path.Combine(tmp, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(tmpFull, StringComparison.OrdinalIgnoreCase)) return new(false, Loc.T("PluginInstaller.004", e.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: true);
            }

            // 4) 宣告的檔案都要真的存在
            if (!m.IsDataOnly && !File.Exists(Path.Combine(tmp, m.Main))) return new(false, Loc.T("PluginInstaller.006", m.Main));
            foreach (var f in m.ModNames.Values)
            {
                var fp = Path.GetFullPath(Path.Combine(tmp, f));
                if (!fp.StartsWith(tmpFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(fp)) return new(false, Loc.T("PluginInstaller.006", f));
                try { _ = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(fp)) ?? throw new InvalidDataException(); }
                catch { return new(false, Loc.T("PluginInstaller.007", f)); }
            }

            // 5) 換進插件資料夾（資料夾名稱＝manifest.id）；舊版先改名備份，成功才刪
            Directory.CreateDirectory(PluginStore.Dir);
            var target = Path.Combine(PluginStore.Dir, m.Id);
            var updated = Directory.Exists(target);
            string? backup = null;
            if (updated)
            {
                backup = target + ".old-" + Guid.NewGuid().ToString("N")[..6];
                Directory.Move(target, backup);
            }
            try { Directory.Move(tmp, target); tmp = null; }
            catch
            {
                if (backup is not null) { try { Directory.Move(backup, target); } catch { } }
                throw;
            }
            if (backup is not null) { try { Directory.Delete(backup, true); } catch { } }

            return new(true, Loc.T(updated ? "PluginInstaller.009" : "PluginInstaller.008", m.Name), m.Id, updated, m.IsDataOnly);
        }
        catch (InvalidDataException) { return new(false, Loc.T("PluginInstaller.010")); }
        catch (Exception ex) { return new(false, Loc.T("PluginInstaller.011", ex.Message)); }
        finally { if (tmp is not null) { try { Directory.Delete(tmp, true); } catch { } } }
    }

    static bool IsManifest(string fullName)
    {
        var parts = fullName.Replace('\\', '/').Split('/');
        if (!parts[^1].Equals("plugin.json", StringComparison.OrdinalIgnoreCase)) return false;
        return parts.Length <= 2 && !parts.Any(p => p.StartsWith("__MACOSX", StringComparison.OrdinalIgnoreCase));
    }
}
