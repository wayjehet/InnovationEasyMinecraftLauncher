using System.Text;
using System.Text.Json;
namespace IEML.Core.Services;

/// 模組名稱對照：依目前語言，把模組的英文原名對成當地常用的名字（例如 Create → 機械動力）。
/// 資料在 Lang\modnames.&lt;語言&gt;.json（{"英文原名": "當地名稱", …}）；也可以放在 %AppData%\InnovationEasyLauncher\Lang\ 逐筆覆蓋或新增。
/// 插件翻譯包（zip 匯入的插件，manifest 的 modNames 欄位）會夾在中間：內建 &lt; 插件翻譯包 &lt; 使用者自己的 Lang\ 覆蓋。
/// 搜尋時輸入中文名稱，也會自動換成英文原名去搜（Modrinth／CurseForge 都不認得中文名）。
public static class ModNames
{
    static readonly object Lock = new();
    static string _loadedFor = "";
    static Dictionary<string, string> _byKey = new();         // 正規化後的英文名 → 當地名稱（目前語言）
    static Dictionary<string, string>? _reverseAll;           // 正規化後的當地名稱（所有語言）→ 英文原名

    static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    static string BuiltInDir => Path.Combine(AppContext.BaseDirectory, "Lang");
    static string UserDir => Path.Combine(AppPaths.Root, "Lang");

    // 已啟用插件提供的翻譯檔（語言 → 檔案路徑清單）；由 PluginManager 在載入／啟停插件後呼叫 SetPacks 更新。
    static List<(string Lang, string Path)> _packs = new();

    /// 更新插件翻譯包來源，並讓快取失效（下次查詢時重讀）。傳入順序＝覆蓋順序（後面的蓋前面的）。
    public static void SetPacks(IEnumerable<(string Lang, string Path)> packs)
    {
        lock (Lock) { _packs = packs.ToList(); _loadedFor = ""; _reverseAll = null; }
    }

    // 已啟用資源包提供的翻譯檔；由 ThemePackManager 在資源包變動後呼叫 SetThemePacks 更新（低優先 → 高優先）。
    static List<(string Lang, string Path)> _themePacks = new();

    public static void SetThemePacks(IEnumerable<(string Lang, string Path)> packs)
    {
        lock (Lock) { _themePacks = packs.ToList(); _loadedFor = ""; _reverseAll = null; }
    }

    static bool SameLang(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// 某語言要讀的檔案，依覆蓋順序（內建 → 插件 → 使用者）。
    static IEnumerable<string> FilesFor(string lang)
    {
        yield return Path.Combine(BuiltInDir, $"modnames.{lang}.json");
        foreach (var (l, path) in _packs) if (SameLang(l, lang)) yield return path;
        foreach (var (l, path) in _themePacks) if (SameLang(l, lang)) yield return path;
        yield return Path.Combine(UserDir, $"modnames.{lang}.json");
    }

    /// 所有語言的翻譯檔（反查用）。
    static IEnumerable<string> AllFiles()
    {
        foreach (var dir in new[] { BuiltInDir })
            if (Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir, "modnames.*.json")) yield return f;
        foreach (var (_, path) in _packs) yield return path;
        foreach (var (_, path) in _themePacks) yield return path;
        if (Directory.Exists(UserDir)) foreach (var f in Directory.GetFiles(UserDir, "modnames.*.json")) yield return f;
    }

    static Dictionary<string, string>? ReadFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length <= 5 * 1024 * 1024 ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) : null; }
        catch { return null; }
    }

    static void Ensure()
    {
        var lang = Loc.Instance.Language;
        lock (Lock)
        {
            if (_loadedFor == lang) return;
            var map = new Dictionary<string, string>();
            foreach (var file in FilesFor(lang))
                if (ReadFile(file) is { } d)
                    foreach (var kv in d)
                    {
                        var k = Norm(kv.Key);
                        if (k.Length > 0 && !string.IsNullOrWhiteSpace(kv.Value)) map[k] = kv.Value.Trim();
                    }
            _byKey = map; _loadedFor = lang;
        }
    }

    static Dictionary<string, string> ReverseAll()
    {
        lock (Lock)
        {
            if (_reverseAll is not null) return _reverseAll;
            var rev = new Dictionary<string, string>();
            foreach (var f in AllFiles())
                if (ReadFile(f) is { } d)
                    foreach (var kv in d)
                    {
                        var k = Norm(kv.Value ?? "");
                        if (k.Length > 0 && !string.IsNullOrWhiteSpace(kv.Key)) rev[k] = kv.Key.Trim();
                    }
            return _reverseAll = rev;
        }
    }

    /// 目前語言下這個模組的名稱；沒有對照就回傳 null。用標題或 slug（網址名）都查得到。
    public static string? Lookup(string title, string? slug = null)
    {
        Ensure();
        if (_byKey.TryGetValue(Norm(title), out var n)) return n;
        if (!string.IsNullOrEmpty(slug) && _byKey.TryGetValue(Norm(slug), out n)) return n;
        return null;
    }

    /// 列表上顯示的名稱：有對照就是「當地名稱（原名）」，沒有就是原名。
    public static string Format(string title, string? slug = null)
    {
        var n = Lookup(title, slug);
        return n is null || n.Equals(title, StringComparison.OrdinalIgnoreCase) ? title : $"{n}（{title}）";
    }

    /// 搜尋字串含中文時，換成英文原名：完全相同優先，其次是名稱裡包含這段字的最短那個；找不到就原樣搜尋。
    public static string ResolveQuery(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return "";
        if (!q.Any(c => c >= '\u4e00' && c <= '\u9fff')) return q;
        var nq = Norm(q);
        if (nq.Length == 0) return q;
        var rev = ReverseAll();
        if (rev.TryGetValue(nq, out var exact)) return exact;
        string? best = null; int bestLen = int.MaxValue;
        foreach (var kv in rev)
            if (kv.Key.Contains(nq) && kv.Key.Length < bestLen) { best = kv.Value; bestLen = kv.Key.Length; }
        return best ?? q;
    }
}
