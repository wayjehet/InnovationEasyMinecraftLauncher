using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace IEML.Core.Services;

public sealed record LangItem(string Code, string Name);

/// <summary>語言系統：切換語言即時生效（XAML 用 {l:T Key} 綁定，程式碼用 Loc.T("Key", args)）。</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();
    /// 內建的四種語言。
    public static readonly LangItem[] BuiltIn =
    {
        new("zh-TW", "繁體中文"), new("zh-CN", "简体中文"), new("ja", "日本語"), new("en", "English"),
    };
    /// 資源包提供的語言檔（由 ThemePackManager.HookLanguage 設定）：語言代碼 → 檔案路徑（低優先 → 高優先）。
    public static Func<string, IEnumerable<string>>? PackFiles { get; set; }
    /// 資源包新增的語言（內建四種以外）。
    public static Func<IEnumerable<LangItem>>? PackLanguages { get; set; }
    /// 所有可選的語言＝內建 ＋ 啟用中資源包新增的。
    public static LangItem[] Languages
    {
        get
        {
            var list = new List<LangItem>(BuiltIn);
            try { if (PackLanguages?.Invoke() is { } extra) list.AddRange(extra); } catch { }
            return list.ToArray();
        }
    }
    static string? _pending;   // 已儲存、但目前還找不到的語言（資源包沒啟用）；資源包回來時自動切回
    const string Fallback = "zh-TW";

    Dictionary<string, string> _cur = new(), _fb = new();
    string _lang = Fallback;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>語言切換後觸發；程式碼裡「設定一次就不再更新」的文字，在這裡重新設定。</summary>
    public static event Action? LanguageChanged;

    static string SettingPath => Path.Combine(AppPaths.Root, "language.txt");
    public string Language => _lang;

    /// <summary>啟動時呼叫一次：讀取已儲存的語言，沒有就依系統語言挑。</summary>
    public static void Init()
    {
        var code = "";
        try { if (File.Exists(SettingPath)) code = File.ReadAllText(SettingPath).Trim(); } catch { }
        if (!BuiltIn.Any(l => l.Code == code)) { if (code.Length > 0) _pending = code; code = FromSystem(); }   // 資源包的語言要等資源包接上才認得（App 啟動後呼叫 Reload）
        Instance._fb = Load(Fallback);
        Instance._cur = code == Fallback ? Instance._fb : Load(code);
        Instance._lang = code;
    }

    static string FromSystem()
    {
        var c = CultureInfo.CurrentUICulture;
        var n = c.Name;
        if (n.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return n.Contains("TW") || n.Contains("HK") || n.Contains("MO") || n.Contains("Hant") ? "zh-TW" : "zh-CN";
        if (c.TwoLetterISOLanguageName == "ja") return "ja";
        return "en";
    }

    /// <summary>先讀隨程式附的 Lang\xx.json，再用 %AppData%\InnovationEasyLauncher\Lang\xx.json 逐鍵覆蓋（使用者可自行改譯文）。</summary>
    static Dictionary<string, string> Load(string code)
    {
        var d = new Dictionary<string, string>();
        // 蓋的順序：內建 → 資源包（清單上面的優先）→ 使用者自己的 %AppData%\Lang
        var paths = new List<string> { Path.Combine(AppContext.BaseDirectory, "Lang", code + ".json") };
        try { if (PackFiles?.Invoke(code) is { } pf) paths.AddRange(pf); } catch { }
        paths.Add(Path.Combine(AppPaths.Root, "Lang", code + ".json"));
        foreach (var p in paths)
        {
            try
            {
                if (!File.Exists(p)) continue;
                var part = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(p));
                if (part != null) foreach (var kv in part) d[kv.Key] = kv.Value;
            }
            catch { /* 壞掉的語言檔就略過，缺的鍵會退回繁體中文 */ }
        }
        return d;
    }

    public static void SetLanguage(string code)
    {
        if (code == Instance._lang || !Languages.Any(l => l.Code == code)) return;
        _pending = null;
        Instance._cur = code == Fallback ? Instance._fb : Load(code);
        Instance._lang = code;
        try { File.WriteAllText(SettingPath, code); } catch { }
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    /// 重新載入語言檔並立刻套用（資源包啟用／停用／匯入／移除之後呼叫）。
    public static void Reload()
    {
        var i = Instance;
        var want = _pending ?? i._lang;
        if (Languages.Any(l => l.Code == want)) _pending = null;
        else { _pending = want; want = FromSystem(); }   // 提供這個語言的資源包不在了：暫時退回系統語言，資源包回來會自動切回
        i._fb = Load(Fallback);
        i._cur = want == Fallback ? i._fb : Load(want);
        i._lang = want;
        i.PropertyChanged?.Invoke(i, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    public string Get(string key) =>
        _cur.TryGetValue(key, out var s) ? s : _fb.TryGetValue(key, out s) ? s : key;

    /// <summary>取得譯文；有帶參數才套 string.Format（所以沒參數的文字裡有大括號也沒關係）。</summary>
    public static string T(string key, params object?[] args)
    {
        var s = Instance.Get(key);
        if (args.Length == 0) return s;
        try { return string.Format(s, args); } catch (FormatException) { return s; }
    }
}
