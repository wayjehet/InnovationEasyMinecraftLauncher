using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IEML.Core.Services;
namespace IEML.App;

/// 資源包資訊（已匯入的一包）。
public sealed class ThemePackInfo
{
    public string Id { get; init; } = "";
    /// 標題／簡介：可分語言（key＝語言代碼，"" ＝預設）；Name／Description 依目前語言挑。
    public Dictionary<string, string> Names { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Descriptions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Name => ThemePackManager.Pick(Names) is { Length: > 0 } n ? n : Id;
    public string Description => ThemePackManager.Pick(Descriptions);
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";
    public string Dir { get; init; } = "";
    /// 這包有的圖（部位名，不含 .png，含 _hover 等狀態圖）。
    public HashSet<string> Textures { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// 九宮格／像素風設定（key＝部位名）。
    public Dictionary<string, SkinOptions> Options { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// 配色（Accent／Window／Panel／Line／Text／Muted／OnAccent → #RRGGBB）。
    public Dictionary<string, string> Colors { get; init; } = new();

    /// gui 資料夾裡的素材檔名（含副檔名：.png／.gif／.webp／.mp4／.webm）。
    public HashSet<string> Files { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// 語言包：語言代碼 → 檔案（assets/ieml/lang/xx.json）；modnames.xx.json 另放 ModNameFiles。
    public Dictionary<string, string> LangFiles { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ModNameFiles { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// 這包新增的語言顯示名稱（pack.mcmeta 的 ieml.languages：{"ko":"한국어"}）。
    public Dictionary<string, string> Languages { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int AnimatedCount => Files.Count(f => !f.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

    public string GuiDir => Path.Combine(Dir, "gui");
    public string? IconPath { get { var p = Path.Combine(Dir, "pack.png"); return File.Exists(p) ? p : null; } }
}

/// 資源包（主題包）：格式仿 Minecraft 材質包。
///   pack.mcmeta                                   {"pack":{"pack_format":1,"description":"…"},"ieml":{"name","author","version","id","colors":{…}}}
///   pack.png                                      預覽圖（選用）
///   assets/ieml/textures/gui/部位名.png            圖（部位名見 Assets\README.txt；狀態圖 部位名_hover.png 等）
///   assets/ieml/textures/gui/部位名.png.mcmeta     {"gui":{"scaling":{"type":"nine_slice","border":8}},"ieml":{"pixel":true}}
/// 也相容舊的素材包（根目錄放 PNG＋skin.json）。匯入到 %AppData%\…\ThemePacks\&lt;id&gt;\，不會動使用者自己放的圖。
/// 圖片優先順序：使用者自己的 Assets\ ＞ 啟用中的資源包（清單上面的優先）＞ exe 旁的 Assets\ ＞ 內建預設。
public sealed class ThemePackManager
{
    public static ThemePackManager Instance { get; } = new();

    public const string GuiPath = "assets/ieml/textures/gui/";
    public const string LangPath = "assets/ieml/lang/";
    public static string Root => Path.Combine(AppPaths.Root, "ThemePacks");
    static string StatePath => Path.Combine(AppPaths.Root, "themepacks.json");

    const int MaxEntries = 400;
    const long MaxFile = 20L * 1024 * 1024;
    const long MaxTotal = 200L * 1024 * 1024;
    const long MaxMeta = 64 * 1024;
    const long MaxVideo = 100L * 1024 * 1024;
    const long MaxLang = 2L * 1024 * 1024;
    const int MaxPixels = 8192;

    public sealed record ImportResult(bool Ok, string Message, ThemePackInfo? Pack = null);

    bool _loaded;
    Dictionary<string, ThemePackInfo> _byId = new(StringComparer.OrdinalIgnoreCase);
    public List<ThemePackInfo> Packs { get; private set; } = new();
    /// 啟用中的資源包 id，越前面越優先。
    public List<string> Active { get; private set; } = new();

    /// 資源包或啟用狀態改變（UI 執行緒）。
    public event Action? Changed;

    // ───────────── 載入 ─────────────
    void EnsureLoaded() { if (!_loaded) Load(); }

    public void Load()
    {
        _loaded = true;
        var list = new List<ThemePackInfo>();
        try
        {
            Directory.CreateDirectory(Root);
            foreach (var d in Directory.EnumerateDirectories(Root).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(d).StartsWith('.')) continue;
                if (ReadInfo(d) is { } info) list.Add(info);
            }
        }
        catch { }
        Packs = list;
        _byId = list.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

        var act = new List<string>();
        try
        {
            if (File.Exists(StatePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                if (doc.RootElement.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.Array)
                    foreach (var e in a.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.String && e.GetString() is { } id && _byId.ContainsKey(id) && !act.Contains(id, StringComparer.OrdinalIgnoreCase))
                            act.Add(_byId[id].Id);
            }
        }
        catch { }
        Active = act;
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new { active = Active }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    static ThemePackInfo? ReadInfo(string dir)
    {
        var id = Path.GetFileName(dir);
        var meta = ReadMeta(Path.Combine(dir, "pack.mcmeta"));
        var gui = Path.Combine(dir, "gui");
        var tex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opts = new Dictionary<string, SkinOptions>(StringComparer.OrdinalIgnoreCase);

        // 舊格式的 skin.json 先放進去，之後有 .png.mcmeta 的再蓋掉
        try
        {
            var legacy = Path.Combine(dir, "skin.json");
            if (File.Exists(legacy) && new FileInfo(legacy).Length <= MaxMeta &&
                JsonSerializer.Deserialize<Dictionary<string, SkinOptions>>(File.ReadAllText(legacy)) is { } d)
                foreach (var kv in d) opts[BaseKeyLite(kv.Key)] = new SkinOptions { Slice = Math.Clamp(kv.Value.Slice, 0, 2048), Pixel = kv.Value.Pixel };
        }
        catch { }

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(gui))
        {
            foreach (var f in Directory.EnumerateFiles(gui))
            {
                var fn = Path.GetFileName(f);
                if (ArtAssets.IsMediaName(fn)) { tex.Add(ArtAssets.StripExt(fn)); files.Add(fn); }
                else if (fn.EndsWith(".mcmeta", StringComparison.OrdinalIgnoreCase))
                {
                    var inner = fn[..^".mcmeta".Length];      // 例：background.gif／btn_primary.png
                    if (ArtAssets.IsMediaName(inner) && ReadTextureMeta(f) is { } o) opts[BaseKeyLite(ArtAssets.StripExt(inner))] = o;
                }
            }
        }

        // 語言包：assets/ieml/lang/xx.json、modnames.xx.json
        var langs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var modn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var langDir = Path.Combine(dir, "lang");
        if (Directory.Exists(langDir))
            foreach (var f in Directory.EnumerateFiles(langDir, "*.json"))
            {
                var stem = Path.GetFileNameWithoutExtension(f);
                if (stem.StartsWith("modnames.", StringComparison.OrdinalIgnoreCase)) { var c = stem["modnames.".Length..]; if (LangRx.IsMatch(c)) modn[c] = f; }
                else if (LangRx.IsMatch(stem)) langs[stem] = f;
            }
        if (tex.Count == 0 && meta.Colors.Count == 0 && langs.Count == 0 && modn.Count == 0) return null;

        return new ThemePackInfo
        {
            Id = id, Dir = dir, Textures = tex, Options = opts, Colors = meta.Colors,
            Names = meta.Names, Descriptions = meta.Descriptions, Author = meta.Author, Version = meta.Version,
            Files = files, LangFiles = langs, ModNameFiles = modn, Languages = meta.Languages
        };
    }

    sealed record Meta(Dictionary<string, string> Names, string Author, Dictionary<string, string> Descriptions, string Version, string? Id, Dictionary<string, string> Colors, Dictionary<string, string> Languages);

    static readonly Regex LangRx = new("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})?$", RegexOptions.Compiled);

    static string Str(JsonElement e, string name, int max = 200)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var s = (v.GetString() ?? "").Trim();
        return s.Length > max ? s[..max] : s;
    }

    /// 讀「字串」或「{語言代碼: 字串}」。"default"／"text" 視為預設（key ""）；MC 的文字元件 {"text":"…"} 也能讀。
    static Dictionary<string, string> ReadLocalized(JsonElement e, int max)
    {
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string Clip(string? raw, int limit) { raw = (raw ?? "").Trim(); return raw.Length > limit ? raw[..limit] : raw; }
        if (e.ValueKind == JsonValueKind.String) { var one = Clip(e.GetString(), max); if (one.Length > 0) m[""] = one; }
        else if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
            {
                if (m.Count >= 12 || p.Value.ValueKind != JsonValueKind.String) continue;
                var key = p.Name.Equals("default", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("text", StringComparison.OrdinalIgnoreCase) ? "" : p.Name;
                if (key.Length > 0 && !LangRx.IsMatch(key)) continue;
                var text = Clip(p.Value.GetString(), max);
                if (text.Length > 0) m[key] = text;
            }
        return m;
    }

    /// 依目前語言挑一段文字：完全相同的語言 ＞ 同語系（zh-CN 對 zh-TW）＞ 預設 ＞ en ＞ 隨便一個。
    public static string Pick(Dictionary<string, string> m)
    {
        if (m.Count == 0) return "";
        var lang = Loc.Instance.Language;
        if (m.TryGetValue(lang, out var s)) return s;
        var pre = lang.Split('-')[0];
        foreach (var kv in m) if (kv.Key.Length > 0 && kv.Key.Split('-')[0].Equals(pre, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        if (m.TryGetValue("", out s)) return s;
        if (m.TryGetValue("en", out s)) return s;
        return m.Values.First();
    }

    static Meta ReadMeta(string path)
    {
        var colors = new Dictionary<string, string>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var descs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var langs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string author = "", ver = "", id = "";
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxMeta)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var root = doc.RootElement;
                if (root.TryGetProperty("pack", out var pk) && pk.ValueKind == JsonValueKind.Object && pk.TryGetProperty("description", out var d))
                    descs = ReadLocalized(d, 400);                       // MC 原本的 pack.description（字串或文字元件）
                if (root.TryGetProperty("ieml", out var ie) && ie.ValueKind == JsonValueKind.Object)
                {
                    if (ie.TryGetProperty("name", out var nm)) names = ReadLocalized(nm, 80);
                    if (ie.TryGetProperty("description", out var ds) && ReadLocalized(ds, 400) is { Count: > 0 } dl) descs = dl;   // 有 ieml.description 就以它為準
                    author = Str(ie, "author", 80); ver = Str(ie, "version", 30); id = Str(ie, "id", 40);
                    if (ie.TryGetProperty("languages", out var lg) && lg.ValueKind == JsonValueKind.Object)
                        foreach (var p in lg.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String && LangRx.IsMatch(p.Name) && langs.Count < 24)
                            { var nm2 = (p.Value.GetString() ?? "").Trim(); if (nm2.Length > 0) langs[p.Name] = nm2.Length > 40 ? nm2[..40] : nm2; }
                    if (ie.TryGetProperty("colors", out var cs) && cs.ValueKind == JsonValueKind.Object)
                        foreach (var p in cs.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String && ThemeSettings.Parts.Any(x => x.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
                                && ThemeSettings.TryParse(p.Value.GetString(), out var c))
                                colors[ThemeSettings.Parts.First(x => x.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Key] = ThemeSettings.ToHex(c);
                }
            }
        }
        catch { }
        return new Meta(names, author, descs, ver, id.Length > 0 ? id : null, colors, langs);
    }

    /// 和 SkinManager.BaseKey 一樣，但不碰 SkinManager 的靜態欄位（它們在初始化時會呼叫 Loc.T，語言系統還沒好時不能觸發）。
    static string BaseKeyLite(string key)
    {
        key = ArtAssets.StripExt(key.Trim());
        foreach (var suf in new[] { "_hover", "_pressed", "_disabled" })
            if (key.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) return key[..^suf.Length];
        return key;
    }

    static SkinOptions? ReadTextureMeta(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxMeta) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = doc.RootElement;
            int slice = 0; bool pixel = false;
            if (root.TryGetProperty("gui", out var g) && g.ValueKind == JsonValueKind.Object
                && g.TryGetProperty("scaling", out var sc) && sc.ValueKind == JsonValueKind.Object
                && sc.TryGetProperty("border", out var b))
            {
                if (b.ValueKind == JsonValueKind.Number) slice = b.GetInt32();
                else if (b.ValueKind == JsonValueKind.Object)
                    foreach (var p in b.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) slice = Math.Max(slice, p.Value.GetInt32());
            }
            if (root.TryGetProperty("ieml", out var ie) && ie.ValueKind == JsonValueKind.Object
                && ie.TryGetProperty("pixel", out var px) && px.ValueKind is JsonValueKind.True or JsonValueKind.False) pixel = px.GetBoolean();
            return new SkinOptions { Slice = Math.Clamp(slice, 0, 2048), Pixel = pixel };
        }
        catch { return null; }
    }

    // ───────────── 查詢（給 ArtAssets／SkinManager 用） ─────────────
    /// 在啟用中的資源包裡找圖；沒有回傳 null。name 是像 "btn_launch.png" 的單純檔名。
    public string? Find(string name)
    {
        EnsureLoaded();
        if (Active.Count == 0 || name != Path.GetFileName(name) || !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        var key = name[..^4];
        foreach (var id in Active)
            if (_byId.TryGetValue(id, out var p) && p.Textures.Contains(key))
            {
                var path = Path.Combine(p.GuiDir, name);
                if (File.Exists(path)) return path;
            }
        return null;
    }

    /// 在啟用中的資源包裡找部位素材（含動圖、影片）；同一包內影片 ＞ 動圖 ＞ PNG。
    public ArtFile? FindMedia(string key, bool allowVideo)
    {
        EnsureLoaded();
        foreach (var id in Active)
            if (_byId.TryGetValue(id, out var p) && p.Textures.Contains(key))
                foreach (var (ext, kind) in ArtAssets.MediaExts)
                {
                    if (kind == MediaKind.Video && !allowVideo) continue;
                    var fn = key + ext;
                    if (!p.Files.Contains(fn)) continue;
                    var path = Path.Combine(p.GuiDir, fn);
                    if (File.Exists(path) && !SkinManager.IsFailed(path)) return new ArtFile(path, kind);
                }
        return null;
    }

    // ───────────── 語言包（給 Loc／ModNames 用） ─────────────
    /// 啟用中的資源包提供的某語言檔，依「低優先 → 高優先」排列（後面的蓋前面的；清單上面的包優先）。
    public IEnumerable<string> LangFilesFor(string code)
    {
        EnsureLoaded();
        for (int i = Active.Count - 1; i >= 0; i--)
            if (_byId.TryGetValue(Active[i], out var p) && p.LangFiles.TryGetValue(code, out var f) && File.Exists(f)) yield return f;
    }

    /// 啟用中的資源包提供的模組名稱對照檔（語言, 路徑），低優先 → 高優先。
    public List<(string Lang, string Path)> ModNameFiles()
    {
        EnsureLoaded();
        var r = new List<(string, string)>();
        for (int i = Active.Count - 1; i >= 0; i--)
            if (_byId.TryGetValue(Active[i], out var p))
                foreach (var kv in p.ModNameFiles) if (File.Exists(kv.Value)) r.Add((kv.Key, kv.Value));
        return r;
    }

    /// 資源包新增的語言（內建四種以外），顯示名稱取 ieml.languages，沒寫就用代碼。
    public List<LangItem> ExtraLanguages()
    {
        EnsureLoaded();
        var r = new List<LangItem>();
        foreach (var id in Active)
            if (_byId.TryGetValue(id, out var p))
                foreach (var code in p.LangFiles.Keys)
                {
                    if (Loc.BuiltIn.Any(b => b.Code.Equals(code, StringComparison.OrdinalIgnoreCase))) continue;
                    if (r.Any(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase))) continue;
                    r.Add(new LangItem(code, p.Languages.TryGetValue(code, out var nm) ? nm : code));
                }
        return r;
    }

    /// 啟動時呼叫一次：把資源包的語言檔接到語言系統與模組名稱對照；之後資源包有變動就重新載入語言。
    public static void HookLanguage()
    {
        Loc.PackFiles = code => Instance.LangFilesFor(code);
        Loc.PackLanguages = () => Instance.ExtraLanguages();
        Instance.Changed += () => { ModNames.SetThemePacks(Instance.ModNameFiles()); Loc.Reload(); };
        ModNames.SetThemePacks(Instance.ModNameFiles());
        Loc.Reload();   // 已儲存的語言若是資源包提供的（例如 ko），現在才找得到
    }

    /// 這個部位的拉伸設定：取「提供這個部位圖片」的那一包（排在前面的優先）；沒有就 null。
    public SkinOptions? OptionsFor(string baseKey)
    {
        EnsureLoaded();
        foreach (var id in Active)
            if (_byId.TryGetValue(id, out var p) &&
                (p.Textures.Contains(baseKey) || new[] { "_hover", "_pressed", "_disabled" }.Any(suf => p.Textures.Contains(baseKey + suf))))
                return p.Options.TryGetValue(baseKey, out var o) ? o : null;
        return null;
    }

    // ───────────── 啟用／順序／移除 ─────────────
    public void SetActive(string id, bool on)
    {
        EnsureLoaded();
        if (!_byId.TryGetValue(id, out var p)) return;
        Active.RemoveAll(x => x.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
        if (on) Active.Insert(0, p.Id);      // 新啟用的放最上面（最優先）
        Save(); Changed?.Invoke();
    }

    /// 拖放用：把資源包放到「啟用清單」的第 index 個位置之前（index＝放之前清單裡的位置；原本沒啟用就是新啟用）。
    public void Place(string id, int index)
    {
        EnsureLoaded();
        if (!_byId.TryGetValue(id, out var p)) return;
        int cur = Active.FindIndex(x => x.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
        if (cur >= 0) { Active.RemoveAt(cur); if (cur < index) index--; }
        Active.Insert(Math.Clamp(index, 0, Active.Count), p.Id);
        Save(); Changed?.Invoke();
    }

    public void Move(string id, int delta)
    {
        EnsureLoaded();
        int i = Active.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase)), j = i + delta;
        if (i < 0 || j < 0 || j >= Active.Count) return;
        (Active[i], Active[j]) = (Active[j], Active[i]);
        Save(); Changed?.Invoke();
    }

    public void Remove(string id)
    {
        EnsureLoaded();
        if (!_byId.TryGetValue(id, out var p)) return;
        SkinManager.Instance.ReleaseMedia();   // 影片檔播放中會被鎖住，先放開
        try { Directory.Delete(p.Dir, true); } catch { }
        Load();
        Save(); Changed?.Invoke();
    }

    // ───────────── 匯入 ─────────────
    public ImportResult Import(string zipPath)
    {
        string? tmp = null;
        try
        {
            if (!File.Exists(zipPath)) return new(false, Loc.T("ThemePack.030"));
            using var zip = ZipFile.OpenRead(zipPath);
            var all = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e => (E: e, P: e.FullName.Replace('\\', '/')))
                .Where(x => !x.P.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (all.Count == 0 || all.Count > MaxEntries) return new(false, Loc.T("ThemePack.031", MaxEntries));

            // zip 只包了一層資料夾也可以
            var tops = all.Select(x => x.P.Contains('/') ? x.P[..(x.P.IndexOf('/') + 1)] : "").Distinct().ToList();
            var prefix = tops.Count == 1 ? tops[0] : "";

            var tmpRoot = Path.Combine(Root, ".tmp");
            Directory.CreateDirectory(tmpRoot);
            tmp = Path.Combine(tmpRoot, Guid.NewGuid().ToString("N"));
            var tmpGui = Path.Combine(tmp, "gui");
            var tmpLang = Path.Combine(tmp, "lang");
            Directory.CreateDirectory(tmpGui);
            Directory.CreateDirectory(tmpLang);

            // 舊格式（根目錄）先處理、新格式（assets/ieml/textures/gui/）後處理，同名時新格式勝出
            var items = new List<(System.IO.Compression.ZipArchiveEntry E, string Dest, PackItem Kind, int Order)>();
            foreach (var (e, p) in all)
            {
                if (!p.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rel = p[prefix.Length..];
                if (rel.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase)) { items.Add((e, Path.Combine(tmp, "pack.mcmeta"), PackItem.Meta, 2)); continue; }
                if (rel.Equals("pack.png", StringComparison.OrdinalIgnoreCase)) { items.Add((e, Path.Combine(tmp, "pack.png"), PackItem.Png, 2)); continue; }
                if (rel.Equals("skin.json", StringComparison.OrdinalIgnoreCase)) { items.Add((e, Path.Combine(tmp, "skin.json"), PackItem.Meta, 0)); continue; }
                if (rel.StartsWith(LangPath, StringComparison.OrdinalIgnoreCase) && !rel[LangPath.Length..].Contains('/'))
                {
                    var ln = rel[LangPath.Length..];
                    if (IsLangFileName(ln)) items.Add((e, Path.Combine(tmpLang, SafeName(ln)), PackItem.Lang, 2));
                    continue;
                }
                string? file = null; int order = 0;
                if (rel.StartsWith(GuiPath, StringComparison.OrdinalIgnoreCase) && !rel[GuiPath.Length..].Contains('/')) { file = rel[GuiPath.Length..]; order = 2; }
                else if (!rel.Contains('/')) { file = rel; order = 0; }
                if (file is null) continue;
                if (file.EndsWith(".mcmeta", StringComparison.OrdinalIgnoreCase))
                {
                    var inner = file[..^".mcmeta".Length];
                    if (ArtAssets.IsMediaName(inner) && SkinManager.IsKnown(inner)) items.Add((e, Path.Combine(tmpGui, SafeName(file)), PackItem.Meta, order));
                }
                else if (ArtAssets.IsMediaName(file) && SkinManager.IsKnown(file))
                    items.Add((e, Path.Combine(tmpGui, SafeName(file)), KindOfMedia(file), order));
            }

            long total = 0;
            foreach (var it in items.OrderBy(x => x.Order))
            {
                long limit = it.Kind switch { PackItem.Meta => MaxMeta, PackItem.Lang => MaxLang, PackItem.Video => MaxVideo, _ => MaxFile };
                if (it.E.Length > limit || (total += it.E.Length) > MaxTotal) return new(false, Loc.T("ThemePack.034"));
                it.E.ExtractToFile(it.Dest, overwrite: true);
                if (ValidateItem(it.Kind, it.Dest) is { } bad) return new(false, bad);
            }
            int texCount = Directory.EnumerateFiles(tmpGui).Count(f => ArtAssets.IsMediaName(f));
            int langCount = Directory.EnumerateFiles(tmpLang).Count();

            var meta = ReadMeta(Path.Combine(tmp, "pack.mcmeta"));
            if (texCount == 0 && meta.Colors.Count == 0 && langCount == 0) return new(false, Loc.T("ThemePack.032"));

            var id = ValidId(meta.Id) ?? IdFromFileName(zipPath);
            var target = Path.Combine(Root, id);
            string? backup = null;
            SkinManager.Instance.ReleaseMedia();   // 同 id 的舊包若有影片在播，要先放開才能搬走
            if (Directory.Exists(target)) { backup = target + ".old-" + Guid.NewGuid().ToString("N")[..6]; Directory.Move(target, backup); }
            try { Directory.Move(tmp, target); tmp = null; }
            catch { if (backup is not null) { try { Directory.Move(backup, target); } catch { } } throw; }
            if (backup is not null) { try { Directory.Delete(backup, true); } catch { } }

            bool wasActive = _loaded && Active.Contains(id, StringComparer.OrdinalIgnoreCase);
            Load();
            if (!wasActive)
            {
                Active.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                Active.Insert(0, _byId[id].Id);   // 新匯入的直接啟用、放最上面
            }
            Save(); Changed?.Invoke();

            var pack = _byId[id];
            return new(true, Loc.T(wasActive ? "ThemePack.038" : "ThemePack.037", pack.Name, texCount), pack);
        }
        catch (InvalidDataException) { return new(false, Loc.T("ThemePack.035")); }
        catch (Exception ex) { return new(false, Loc.T("ThemePack.036", ex.Message)); }
        finally { if (tmp is not null) { try { Directory.Delete(tmp, true); } catch { } } }
    }

    /// 檔名只留單純字元（部位名本來就只有英數與底線，這裡再保險一次，絕不讓路徑跳出）。
    static string SafeName(string file)
    {
        var n = Path.GetFileName(file);
        foreach (var ch in n) if (!(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-')) throw new InvalidDataException();
        return n;
    }

    enum PackItem { Meta, Png, Anim, Video, Lang }

    static PackItem KindOfMedia(string file)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        return ext switch { ".mp4" or ".webm" => PackItem.Video, ".gif" or ".webp" => PackItem.Anim, _ => PackItem.Png };
    }

    static bool IsLangFileName(string name)
    {
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        var stem = name[..^5];
        if (stem.StartsWith("modnames.", StringComparison.OrdinalIgnoreCase)) stem = stem["modnames.".Length..];
        return LangRx.IsMatch(stem);
    }

    /// 解壓後逐檔檢查；有問題回傳錯誤訊息（整包匯入失敗），沒問題 null。
    static string? ValidateItem(PackItem kind, string path)
    {
        var name = Path.GetFileName(path);
        switch (kind)
        {
            case PackItem.Png:
                return PngSizeOk(path) ? null : Loc.T("ThemePack.033", name);
            case PackItem.Anim:
                if (!SkinMediaDecoder.SignatureOk(path)) return name + "：" + Loc.T("Skin.049", Path.GetExtension(path));
                return SkinMediaDecoder.Check(path) is { } e1 ? name + "：" + e1 : null;
            case PackItem.Video:
                return SkinMediaDecoder.SignatureOk(path) ? null : name + "：" + Loc.T("Skin.049", Path.GetExtension(path));
            case PackItem.Lang:
                try
                {
                    var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                    return d is null ? Loc.T("ThemePack.070", name) : null;
                }
                catch { return Loc.T("ThemePack.070", name); }
            default:
                return null;
        }
    }

    static string? ValidId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        id = id.Trim().ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9][a-z0-9._-]{0,39}$") ? id : null;
    }

    static string IdFromFileName(string zipPath)
    {
        var s = new string(Path.GetFileNameWithoutExtension(zipPath).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-').ToArray()).Trim('-', '.');
        if (s.Length > 40) s = s[..40];
        return ValidId(s) ?? "pack-" + Guid.NewGuid().ToString("N")[..6];
    }

    /// 檢查 PNG 檔頭與尺寸（不用解碼整張圖就能擋掉假 PNG 和超大圖）。
    static bool TryPngSize(string path, out int w, out int h)
    {
        w = h = 0;
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[24];
            if (fs.Read(b, 0, 24) < 24) return false;
            byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < 8; i++) if (b[i] != sig[i]) return false;
            w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
            h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
            return true;
        }
        catch { return false; }
    }

    static bool PngSizeOk(string path) => TryPngSize(path, out var w, out var h) && w > 0 && h > 0 && w <= MaxPixels && h <= MaxPixels;

    // ───────────── 資訊（圖示／標題／簡介）編輯 ─────────────
    static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public PackInfoDraft DraftOf(ThemePackInfo p) => new()
    {
        Names = new(p.Names, StringComparer.OrdinalIgnoreCase),
        Descriptions = new(p.Descriptions, StringComparer.OrdinalIgnoreCase),
        Author = p.Author, Version = p.Version
    };

    /// 改一包已匯入資源包的標題／簡介／作者／版本／圖示（不動它的圖片、配色與其他欄位）。
    public void UpdateInfo(string id, PackInfoDraft d)
    {
        EnsureLoaded();
        if (!_byId.TryGetValue(id, out var p)) return;
        byte[]? icon = d.IconPath is { } src ? IconPngBytes(src) : null;     // 先轉圖，失敗就什麼都不改
        var metaPath = Path.Combine(p.Dir, "pack.mcmeta");
        JsonObject? root = null;
        try
        {
            if (File.Exists(metaPath) && new FileInfo(metaPath).Length <= MaxMeta)
                root = JsonNode.Parse(File.ReadAllText(metaPath), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
        }
        catch { }
        File.WriteAllText(metaPath, BuildMeta(root, d, null), new UTF8Encoding(false));
        var iconPath = Path.Combine(p.Dir, "pack.png");
        if (icon is not null) File.WriteAllBytes(iconPath, icon);
        else if (d.ClearIcon) { try { File.Delete(iconPath); } catch { } }
        Load(); Changed?.Invoke();
    }

    static JsonObject Child(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        var n = new JsonObject(); parent[key] = n; return n;
    }

    static void SetStr(JsonObject o, string key, string v)
    {
        v = (v ?? "").Trim();
        if (v.Length == 0) o.Remove(key); else o[key] = v;
    }

    /// 只有一個預設值就寫成字串，有多個語言就寫成 {語言: 文字}。
    static void SetLocalized(JsonObject o, string key, Dictionary<string, string> m)
    {
        var items = m.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToList();
        if (items.Count == 0) { o.Remove(key); return; }
        if (items.Count == 1 && items[0].Key.Length == 0) { o[key] = items[0].Value.Trim(); return; }
        var n = new JsonObject();
        foreach (var kv in items.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)) n[kv.Key.Length == 0 ? "default" : kv.Key] = kv.Value.Trim();
        o[key] = n;
    }

    /// 產生 pack.mcmeta 內容；existing 有值就保留它原本的其他欄位（配色、id、將來的新欄位…）。
    static string BuildMeta(JsonObject? existing, PackInfoDraft d, IDictionary<string, string>? colors)
    {
        var root = existing ?? new JsonObject();
        var pack = Child(root, "pack");
        if (pack["pack_format"] is null) pack["pack_format"] = 1;
        var desc = Pick(d.Descriptions);               // 給一般 MC 工具看的 pack.description
        if (desc.Length > 0) pack["description"] = desc; else pack.Remove("description");
        var ie = Child(root, "ieml");
        SetLocalized(ie, "name", d.Names);
        SetLocalized(ie, "description", d.Descriptions);
        SetStr(ie, "author", d.Author);
        SetStr(ie, "version", d.Version);
        if (colors is not null)
        {
            var c = new JsonObject();
            foreach (var kv in colors) c[kv.Key] = kv.Value;
            ie["colors"] = c;
        }
        return root.ToJsonString(JsonOut);
    }

    /// 任一種圖（png／jpg／bmp／gif）→ 最長邊 ≤ 256 的 PNG，當資源包圖示用。
    public static byte[] IconPngBytes(string src)
    {
        var fi = new FileInfo(src);
        if (!fi.Exists || fi.Length > 10L * 1024 * 1024) throw new InvalidDataException(Loc.T("ThemePack.066", Path.GetFileName(src)));
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.UriSource = new Uri(Path.GetFullPath(src));
        bi.EndInit(); bi.Freeze();
        BitmapSource img = bi;
        int max = Math.Max(bi.PixelWidth, bi.PixelHeight);
        if (max > 256)
        {
            double k = 256.0 / max;
            var tb = new TransformedBitmap(bi, new ScaleTransform(k, k));
            tb.Freeze(); img = tb;
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // 上次匯出填的資訊，下次打開自動帶入
    static string ExportDraftPath => Path.Combine(AppPaths.Root, "themepack-export.json");

    public static PackInfoDraft LoadExportDraft()
    {
        try
        {
            if (File.Exists(ExportDraftPath) && JsonSerializer.Deserialize<PackInfoDraft>(File.ReadAllText(ExportDraftPath)) is { } d)
            {
                d.Names = new(d.Names ?? new(), StringComparer.OrdinalIgnoreCase);
                d.Descriptions = new(d.Descriptions ?? new(), StringComparer.OrdinalIgnoreCase);
                if (d.IconPath is not null && !File.Exists(d.IconPath)) d.IconPath = null;
                return d;
            }
        }
        catch { }
        return new PackInfoDraft();
    }

    public static void SaveExportDraft(PackInfoDraft d)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ExportDraftPath)!);
            File.WriteAllText(ExportDraftPath, JsonSerializer.Serialize(d, JsonOut));
        }
        catch { }
    }

    // ───────────── 匯出 ─────────────
    /// 把使用者自己放在素材資料夾的圖＋目前配色＋填好的資訊，輸出成資源包 zip。回傳圖片張數。
    public int Export(string zipPath, PackInfoDraft info, IDictionary<string, string> colors)
    {
        byte[]? icon = info.IconPath is { } ip ? IconPngBytes(ip) : null;    // 先轉圖，失敗就不產生壞檔
        if (File.Exists(zipPath)) File.Delete(zipPath);
        int n = 0;
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        void Text(string name, string content)
        {
            var en = z.CreateEntry(name);
            using var w = new StreamWriter(en.Open(), new UTF8Encoding(false));
            w.Write(content);
        }

        Text("pack.mcmeta", BuildMeta(null, info, colors));
        if (icon is not null)
        {
            using var es = z.CreateEntry("pack.png").Open();
            es.Write(icon, 0, icon.Length);
        }

        var dir = ArtAssets.UserDir;
        if (Directory.Exists(dir))
            foreach (var f in Directory.EnumerateFiles(dir).Where(x => ArtAssets.IsMediaName(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var key = Path.GetFileNameWithoutExtension(f);
                if (!SkinManager.IsKnown(key)) continue;
                z.CreateEntryFromFile(f, GuiPath + Path.GetFileName(f)); n++;
                var o = SkinManager.Instance.Options(key);
                if (SkinManager.BaseKey(key).Equals(key, StringComparison.OrdinalIgnoreCase) && (o.Slice > 0 || o.Pixel))
                {
                    var m = new Dictionary<string, object>();
                    if (o.Slice > 0 && f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && TryPngSize(f, out var pw, out var ph))
                        m["gui"] = new { scaling = new { type = "nine_slice", width = pw, height = ph, border = o.Slice } };
                    m["ieml"] = new { pixel = o.Pixel };
                    Text(GuiPath + Path.GetFileName(f) + ".mcmeta", JsonSerializer.Serialize(m, JsonOut));
                }
            }
        return n;
    }
}

/// 資源包的「資訊」草稿（編輯表單用）：標題與簡介可分語言（key＝語言代碼，"" ＝所有語言的預設）。
public sealed class PackInfoDraft
{
    public Dictionary<string, string> Names { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Descriptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Author { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    /// 新選的圖示來源檔（匯出：放進包；編輯：覆蓋原圖示）。null＝不變。
    public string? IconPath { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ClearIcon { get; set; }
}
