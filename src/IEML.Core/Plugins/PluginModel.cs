using System.Text.Json;
using System.Text.RegularExpressions;
using IEML.Core.Services;
namespace IEML.Core.Plugins;

/// 插件權限清單。全部預設關閉；插件必須在 manifest 宣告、使用者再逐項勾選才算有效。
public static class Perm
{
    public const string UiPage = "ui.page", UiDialog = "ui.dialog", UiToast = "ui.toast", Hooks = "hooks",
        Storage = "storage", InstancesRead = "instances.read", AccountsRead = "accounts.read",
        TokenRead = "token.read", NetHttp = "net.http", Exec = "exec";

    /// 權限 → (顯示說明, 是否高風險)。
    public static readonly IReadOnlyDictionary<string, (string Text, bool Dangerous)> All = new Dictionary<string, (string, bool)>
    {
        [UiPage] = (Loc.T("PluginModel.001"), false),
        [UiDialog] = (Loc.T("PluginModel.002"), false),
        [UiToast] = (Loc.T("PluginModel.003"), false),
        [Hooks] = (Loc.T("PluginModel.004"), false),
        [Storage] = (Loc.T("PluginModel.005"), false),
        [InstancesRead] = (Loc.T("PluginModel.006"), false),
        [AccountsRead] = (Loc.T("PluginModel.007"), false),
        [TokenRead] = (Loc.T("PluginModel.008"), true),
        [NetHttp] = (Loc.T("PluginModel.009"), true),
        [Exec] = (Loc.T("PluginModel.010"), true),
    };
}

/// 「更多」頁的內建項目標題：插件釘選的入口不能與這些同名（防仿冒）。新增內建項目時請一併更新。
public static class BuiltInTitles
{
    public static readonly IReadOnlyCollection<string> More = new[]
    {
        Loc.T("Common.060"), Loc.T("Common.062"), Loc.T("Common.066"), Loc.T("Common.037"), Loc.T("Common.063"), Loc.T("Common.078"), Loc.T("Common.079"),
        Loc.T("Common.074"), Loc.T("Common.076"), Loc.T("Common.080"), Loc.T("Common.065"), Loc.T("Common.077"), Loc.T("Common.069"),
    };
}

public class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "0.0.0";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Main { get; set; } = "main.js";
    public List<string> Permissions { get; set; } = new();
    /// net.http 允許的網域（完全相符、只能 HTTPS）。
    public List<string> NetworkHosts { get; set; } = new();

    // ───── 插件 2.0（apiVersion ≥ 2 才能用）─────
    /// 1＝舊版（只有同步 http.get）；2＝非同步 http／SSE／金鑰、exec、contributes。
    public int ApiVersion { get; set; } = 1;
    /// 需要的金鑰（實際金鑰由使用者在插件設定頁填入，由主程式保管，插件讀不到）。
    public List<SecretDecl> Secrets { get; set; } = new();
    /// 允許執行的外部程式（需要 exec 權限）。
    public List<ExecDecl> Exec { get; set; } = new();
    /// 想釘選到「更多」頁的入口（需要使用者逐項核准）。
    public ContribDecl Contributes { get; set; } = new();

    // ───── 資料型擴充：模組名稱翻譯包 ─────
    /// 語言代碼 → 插件資料夾內的 json 檔（{"英文原名": "當地名稱"}）。例：{"zh-TW": "modnames.zh-TW.json"}。
    /// 純資料、不執行任何程式；main 留空且沒有任何權限的「純翻譯包」匯入後會直接啟用。
    public Dictionary<string, string> ModNames { get; set; } = new();

    /// 純資料包：沒有 main（不跑 JavaScript）。
    public bool IsDataOnly => string.IsNullOrWhiteSpace(Main);

    static readonly Regex LangRx = new("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})?$", RegexOptions.Compiled);

    static readonly Regex IdRx = new("^[a-z0-9][a-z0-9._-]{1,39}$", RegexOptions.Compiled);
    static readonly Regex HostRx = new("^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?$", RegexOptions.Compiled);

    /// 回傳錯誤訊息；null＝通過。
    public string? Validate()
    {
        if (!IdRx.IsMatch(Id)) return Loc.T("PluginModel.011");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40) return Loc.T("PluginModel.012");
        if (Version.Length > 20 || Author.Length > 40 || Description.Length > 300) return Loc.T("PluginModel.013");
        if (IsDataOnly)
        {
            if (ModNames.Count == 0) return Loc.T("PluginModel.014");   // 沒有 main 就至少要帶一份資料
            if (Permissions.Count > 0 || Secrets.Count > 0 || Exec.Count > 0 || Contributes.Pins.Count > 0 || NetworkHosts.Count > 0)
                return Loc.T("PluginModel.031");                          // 純資料包不能要權限
        }
        else if (Path.IsPathRooted(Main) || Main.Contains("..") || !Main.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            return Loc.T("PluginModel.014");
        if (ModNames.Count > 20) return Loc.T("PluginModel.032");
        foreach (var (lang, file) in ModNames)
        {
            if (!LangRx.IsMatch(lang)) return Loc.T("PluginModel.032");
            if (string.IsNullOrWhiteSpace(file) || Path.IsPathRooted(file) || file.Contains("..") || file.Contains(':')
                || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return Loc.T("PluginModel.032");
        }
        foreach (var p in Permissions) if (!Perm.All.ContainsKey(p)) return Loc.T("PluginModel.015", p);
        if (ApiVersion is < 1 or > 2) return Loc.T("PluginModel.016");
        if (ApiVersion >= 2)
        {
            var he = HttpRules.ValidateHostRules(NetworkHosts);     // 2.0：允許 host:port，不能是 IP
            if (he is not null) return he;
        }
        else foreach (var h in NetworkHosts) if (!HostRx.IsMatch(h)) return Loc.T("PluginModel.017", h);
        if (Permissions.Contains(Perm.NetHttp) && NetworkHosts.Count == 0) return Loc.T("PluginModel.018");

        if (ApiVersion < 2 && (Secrets.Count > 0 || Exec.Count > 0 || Contributes.Pins.Count > 0))
            return Loc.T("PluginModel.019");
        if (Permissions.Contains(Perm.Exec) && ApiVersion < 2) return Loc.T("PluginModel.020");

        if (Secrets.Count > 4) return Loc.T("PluginModel.021");
        var seenSecrets = new HashSet<string>();
        foreach (var sd in Secrets)
        {
            var se = sd.Validate(NetworkHosts);
            if (se is not null) return se;
            if (!seenSecrets.Add(sd.Name)) return Loc.T("PluginModel.022", sd.Name);
        }
        if (Secrets.Count > 0 && !Permissions.Contains(Perm.NetHttp)) return Loc.T("PluginModel.023");

        var ee = ExecDecl.ValidateAll(Exec);
        if (ee is not null) return ee;
        if (Exec.Count > 0 && !Permissions.Contains(Perm.Exec)) return Loc.T("PluginModel.024");
        if (Permissions.Contains(Perm.Exec) && Exec.Count == 0) return Loc.T("PluginModel.025");

        var ce = Contributes.Validate(ApiVersion, Permissions, BuiltInTitles.More);
        if (ce is not null) return ce;
        return null;
    }
}

/// 使用者對單一插件的設定（存在 plugins.json）。預設：停用、沒有任何權限。
public class PluginState
{
    public bool Enabled { get; set; }
    public List<string> Granted { get; set; } = new();
    /// 釘選入口的核准紀錄：pinId → 核准當時的內容雜湊（內容一變就失效）。
    public Dictionary<string, string> PinApprovals { get; set; } = new();
    /// exec 的同意紀錄（綁協議版本＋插件版本＋exec 清單雜湊，任何一項變動就失效）。
    public ExecConsent? ExecAgreement { get; set; }
}

public class InstalledPlugin
{
    public PluginManifest Manifest { get; set; } = new();
    public string Dir { get; set; } = "";
    public string? Error { get; set; }
}

public class PluginStore
{
    public static string Dir => Path.Combine(AppPaths.Root, "plugins");
    static string StatePath => Path.Combine(AppPaths.Root, "plugins.json");
    internal static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public Dictionary<string, PluginState> States { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (File.Exists(StatePath))
                States = JsonSerializer.Deserialize<Dictionary<string, PluginState>>(File.ReadAllText(StatePath), Opt) ?? new();
        }
        catch { States = new(); }                    // 壞掉就當全部沒授權（最安全的預設）
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Root);
        var tmp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(States, Opt));
            File.Move(tmp, StatePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public PluginState StateOf(string id)
    {
        if (!States.TryGetValue(id, out var s)) States[id] = s = new PluginState();
        return s;
    }

    /// 掃描插件資料夾；每個子資料夾要有 plugin.json，且 manifest.id 必須等於資料夾名稱（避免冒名）。
    public List<InstalledPlugin> Discover()
    {
        var list = new List<InstalledPlugin>();
        Directory.CreateDirectory(Dir);
        foreach (var dir in Directory.GetDirectories(Dir))
        {
            var folder = Path.GetFileName(dir);
            var item = new InstalledPlugin { Dir = dir, Manifest = new PluginManifest { Id = folder, Name = folder } };
            var mf = Path.Combine(dir, "plugin.json");
            try
            {
                if (!File.Exists(mf)) continue;
                if (new FileInfo(mf).Length > 64 * 1024) throw new InvalidDataException(Loc.T("PluginModel.026"));
                var m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(mf), Opt) ?? throw new InvalidDataException(Loc.T("PluginModel.027"));
                item.Manifest = m;
                item.Error = m.Validate();
                if (item.Error is null && m.Id != folder) item.Error = Loc.T("PluginModel.028", m.Id, folder);
                m.Permissions = m.Permissions.Distinct().ToList();
            }
            catch (Exception ex) { item.Error = Loc.T("PluginModel.029") + ex.Message; }
            list.Add(item);
        }
        return list.OrderBy(p => p.Manifest.Name).ToList();
    }
}
