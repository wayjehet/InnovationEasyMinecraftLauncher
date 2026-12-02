using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CmlLib.Core;
using IEML.Core.Models;
namespace IEML.Core.Services;

/// 傳統 .minecraft 目錄中的一個版本（versions\&lt;名稱&gt;\&lt;名稱&gt;.json）。
public sealed record LegacyEntry(Guid Id, string Root, string VersionId, string Dir);

/// 支援「傳統目錄」：把有 versions\ 資料夾的實例目錄（例如 .minecraft）裡的每個版本當成一個實例。
/// - 版本隔離：遊戲目錄 ＝ versions\&lt;名稱&gt;\（mods、saves、config 都在裡面）；
///   libraries／assets／runtime 共用根目錄的，與官方啟動器、HMCL、PCL 的做法一致。
/// - 實例 Id 由「根目錄＋版本名稱」雜湊出來，每次掃描都一樣（所以帳號綁定、快速啟動卡片等設定才留得住）。
/// - IEML 自己的設定（記憶體、Java、帳號、伺服器…）存在 versions\&lt;名稱&gt;\ieml-instance.json，不動原本的檔案。
/// - 載入器（Fabric／Forge…）視為「已安裝」：只讀 json 辨識，啟動時不再替它安裝；缺的函式庫／資源仍會由 CmlLib 補齊。
/// - 刪除版本、在傳統目錄建立新實例都不支援（避免誤刪存檔；請用檔案總管或原本的啟動器）。
public static class LegacyInstances
{
    public const string ConfigName = "ieml-instance.json";

    static readonly object Gate = new();
    static Dictionary<Guid, LegacyEntry> _map = new();
    static bool _loaded;

    static LegacyInstances() { InstanceRoots.Changed += () => { lock (Gate) _loaded = false; }; }

    static string Norm(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\', '/'); } catch { return p.Trim(); }
    }

    /// 這個目錄是不是傳統目錄：裡面有 versions 資料夾（IEML 自己的預設實例目錄不算）。
    public static bool IsLegacyRoot(string path)
    {
        try
        {
            return Directory.Exists(Path.Combine(path, "versions"))
                && !string.Equals(Norm(path), Norm(AppPaths.Instances), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static Guid StableId(string root, string name)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes((Norm(root) + "|" + name).ToLowerInvariant()));
        return new Guid(bytes);
    }

    /// 重新掃描所有傳統目錄。
    public static void Refresh()
    {
        var map = new Dictionary<Guid, LegacyEntry>();
        foreach (var root in InstanceRoots.All)
        {
            if (!IsLegacyRoot(root.Path)) continue;
            string[] dirs;
            try { dirs = Directory.GetDirectories(Path.Combine(root.Path, "versions")); } catch { continue; }
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (!File.Exists(Path.Combine(d, name + ".json"))) continue;     // 沒有版本 json 的資料夾不是版本
                var id = StableId(root.Path, name);
                map[id] = new LegacyEntry(id, Norm(root.Path), name, d);
            }
        }
        lock (Gate) { _map = map; _loaded = true; }
    }

    static void EnsureLoaded()
    {
        bool need; lock (Gate) need = !_loaded;
        if (need) Refresh();
    }

    public static bool TryGet(Guid id, [NotNullWhen(true)] out LegacyEntry? entry)
    {
        EnsureLoaded();
        lock (Gate) return _map.TryGetValue(id, out entry);
    }

    public static List<LegacyEntry> EntriesOf(string rootPath)
    {
        EnsureLoaded();
        var n = Norm(rootPath);
        lock (Gate) return _map.Values.Where(e => string.Equals(e.Root, n, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.VersionId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string ConfigPath(LegacyEntry e) => Path.Combine(e.Dir, ConfigName);

    /// 讀出這個版本的 IEML 設定（沒有就用預設），再用版本 json 辨識出的 MC 版本／載入器覆蓋。
    public static async Task<InstanceConfig> LoadAsync(LegacyEntry e)
    {
        var path = ConfigPath(e);
        var existed = File.Exists(path);
        InstanceConfig cfg;
        try { cfg = await JsonStore.ReadAsync(path, () => new InstanceConfig()); }
        catch { cfg = new InstanceConfig(); existed = false; }

        var d = Detect(e);
        cfg.Id = e.Id;
        cfg.McVersion = d.Mc;
        cfg.Loader = d.Loader;
        cfg.LoaderVersion = d.LoaderVersion;
        cfg.LegacyRoot = e.Root;
        cfg.LegacyVersionId = e.VersionId;
        if (!existed || string.IsNullOrWhiteSpace(cfg.Name)) cfg.Name = e.VersionId;
        if (!existed) cfg.CreatedAt = SafeCreated(e.Dir);
        return cfg;
    }

    static DateTime SafeCreated(string dir)
    {
        try { return Directory.GetCreationTimeUtc(dir); } catch { return DateTime.UtcNow; }
    }

    static readonly Regex McRx = new(@"\d+\.\d+(?:\.\d+)?", RegexOptions.Compiled);

    static bool IsMc(string? s) => !string.IsNullOrEmpty(s)
        && Regex.IsMatch(s, @"^(?:1\.\d{1,2}(?:\.\d{1,2})?(?:-(?:pre|rc)\d+)?|\d{2}w\d{1,2}[a-z]|\d{2}\.\d{1,2}(?:\.\d{1,2})?)$");

    /// 合併過的版本 json（HMCL、PCL 整合包常見）沒有 inheritsFrom：從 clientVersion、patches、
    /// 載入器函式庫的版本或啟動參數裡找出真正的 Minecraft 版本。找不到回傳 null。
    static string? McFromJson(JsonElement r)
    {
        // HMCL：clientVersion、patches 裡 id 為 game 的那一項
        if (r.TryGetProperty("clientVersion", out var cv) && cv.ValueKind == JsonValueKind.String && IsMc(cv.GetString())) return cv.GetString();
        if (r.TryGetProperty("patches", out var pt) && pt.ValueKind == JsonValueKind.Array)
            foreach (var p in pt.EnumerateArray())
                if (p.TryGetProperty("id", out var pid) && pid.ValueKind == JsonValueKind.String && pid.GetString() == "game"
                    && p.TryGetProperty("version", out var pv) && pv.ValueKind == JsonValueKind.String && IsMc(pv.GetString()))
                    return pv.GetString();

        // 載入器函式庫：Fabric／Quilt 的 intermediary、Forge 的「MC-Forge版本」、NeoForge 的版本號推回 MC
        if (r.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array)
            foreach (var l in libs.EnumerateArray())
            {
                var n = l.TryGetProperty("name", out var nv) && nv.ValueKind == JsonValueKind.String ? nv.GetString() ?? "" : "";
                var v = n.Contains(':') ? n[(n.LastIndexOf(':') + 1)..] : "";
                if ((n.StartsWith("net.fabricmc:intermediary:") || n.StartsWith("org.quiltmc:hashed:")) && IsMc(v)) return v;
                if (n.StartsWith("net.minecraftforge:forge:"))
                {
                    var dash = v.IndexOf('-');
                    if (dash > 0 && IsMc(v[..dash])) return v[..dash];
                }
                if (n.StartsWith("net.neoforged:neoforge:"))
                {
                    var m = Regex.Match(v, @"^(\d+)\.(\d+)");       // 21.1.77 → 1.21.1；21.0.x → 1.21
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var a) && int.TryParse(m.Groups[2].Value, out var b) && a is >= 20 and <= 25)
                        return "1." + a + (b == 0 ? "" : "." + b);
                }
            }

        // 啟動參數：Forge／NeoForge 會帶 --fml.mcVersion <版本>
        var args = new List<string>();
        if (r.TryGetProperty("arguments", out var ar) && ar.ValueKind == JsonValueKind.Object && ar.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.Array)
            foreach (var a in g.EnumerateArray()) if (a.ValueKind == JsonValueKind.String) args.Add(a.GetString() ?? "");
        if (r.TryGetProperty("minecraftArguments", out var ma) && ma.ValueKind == JsonValueKind.String) args.AddRange((ma.GetString() ?? "").Split(' '));
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i] == "--fml.mcVersion" && IsMc(args[i + 1])) return args[i + 1];
        return null;
    }

    /// 讀版本 json 辨識 MC 版本、載入器與版本。辨識不出來就當原版。
    static (string Mc, LoaderType Loader, string? LoaderVersion) Detect(LegacyEntry e)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(e.Dir, e.VersionId + ".json")));
            var r = doc.RootElement;
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var id = Str("id") ?? e.VersionId;
            var inherits = Str("inheritsFrom");

            var loader = LoaderType.Vanilla;
            string? lv = null;
            if (r.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array)
            {
                foreach (var l in libs.EnumerateArray())
                {
                    var n = l.TryGetProperty("name", out var nv) && nv.ValueKind == JsonValueKind.String ? nv.GetString() ?? "" : "";
                    string Ver() => n[(n.LastIndexOf(':') + 1)..];
                    if (n.StartsWith("net.fabricmc:fabric-loader:")) { loader = LoaderType.Fabric; lv = Ver(); break; }
                    if (n.StartsWith("org.quiltmc:quilt-loader:")) { loader = LoaderType.Quilt; lv = Ver(); break; }
                    if (n.StartsWith("net.neoforged:neoforge:")) { loader = LoaderType.NeoForge; lv = Ver(); break; }
                    if (n.StartsWith("net.neoforged.fancymodloader:")) loader = LoaderType.NeoForge;
                    else if (n.StartsWith("net.minecraftforge:forge:"))
                    {
                        loader = LoaderType.Forge;
                        var v = Ver(); var dash = v.IndexOf('-');
                        lv = dash >= 0 ? v[(dash + 1)..] : v;      // 1.20.1-47.2.0 → 47.2.0
                    }
                    else if (n.StartsWith("net.minecraftforge:fmlloader:") && loader == LoaderType.Vanilla) loader = LoaderType.Forge;
                }
            }
            if (loader == LoaderType.Vanilla)
            {
                var lower = id.ToLowerInvariant();
                if (lower.Contains("neoforge")) loader = LoaderType.NeoForge;
                else if (lower.Contains("forge")) loader = LoaderType.Forge;
                else if (lower.Contains("fabric")) loader = LoaderType.Fabric;
                else if (lower.Contains("quilt")) loader = LoaderType.Quilt;
            }

            var mc = inherits ?? Str("jar") ?? McFromJson(r);
            if (mc is null)
            {
                // 最後手段：從版本名稱猜。整合包常把自己的版本號放進名稱（例如「某整合包-V1.7.1」），
                // 前面有 v／V 的數字是整合包版本，不是 Minecraft 版本，要跳過。
                Match? pick = null;
                foreach (Match m in McRx.Matches(id))
                {
                    bool isPackVer = m.Index > 0 && (id[m.Index - 1] is 'v' or 'V');
                    if (pick is null) pick = m;               // 先記下第一個，全部都像整合包版本時還是用它
                    if (!isPackVer) { pick = m; break; }
                }
                mc = pick is { Success: true } ? pick.Value : id;   // 快照版（如 24w10a）沒有 x.y 格式，就直接用 id
            }
            return (mc, loader, lv);
        }
        catch { return (e.VersionId, LoaderType.Vanilla, null); }
    }

    /// 讓 CmlLib 使用傳統目錄的共用資料夾：遊戲目錄維持版本資料夾（隔離），其餘指向根目錄。
    public static void Apply(MinecraftPath path, string root)
    {
        foreach (var d in new[] { "libraries", "assets", "runtime" })
            Directory.CreateDirectory(Path.Combine(root, d));
        path.Versions = Path.Combine(root, "versions");
        path.Library = Path.Combine(root, "libraries");
        path.Assets = Path.Combine(root, "assets");
        path.Resource = Path.Combine(root, "resources");
        path.Runtime = Path.Combine(root, "runtime");
    }
}
