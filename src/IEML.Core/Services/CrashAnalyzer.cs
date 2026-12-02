using System.Text;
using System.Text.RegularExpressions;
namespace IEML.Core.Services;

/// 一項分析結果（標題與說明都已經是目前語言）。
public sealed record CrashFinding(string Title, string Detail);

/// 崩潰分析結果。
/// Sources＝實際讀了哪些檔；KeyLines＝日誌裡的關鍵錯誤行（可複製給別人看）；CrashFile＝最新的崩潰報告（沒有就 null）。
public sealed record CrashAnalysis(IReadOnlyList<string> Sources, IReadOnlyList<CrashFinding> Findings, string KeyLines, string? CrashFile, string GameDir);

/// 崩潰原因分析：讀 crash-reports、hs_err_pid*.log、logs\latest.log 與這次啟動的輸出，
/// 用一組已知問題的特徵比對，回報最可能的原因與處理方式。純文字比對，不會修改任何檔案。
public static class CrashAnalyzer
{
    const int TailLines = 800;
    const long MaxRead = 3L * 1024 * 1024;

    static readonly RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// since＝這次遊戲的啟動時間（只看這之後產生的崩潰報告）；null＝不限，取最新的。
    public static CrashAnalysis Analyze(string gameDir, DateTime? since = null)
    {
        var sources = new List<string>();
        var texts = new List<string>();
        string? crashFile = Newest(Path.Combine(gameDir, "crash-reports"), "crash-*.txt", since);
        string crashText = "";
        if (crashFile is not null) { crashText = ReadHead(crashFile); texts.Add(crashText); sources.Add(Path.GetFileName(crashFile)); }

        var hs = Newest(gameDir, "hs_err_pid*.log", since);
        if (hs is not null) { texts.Add(ReadHead(hs)); sources.Add(Path.GetFileName(hs)); }

        var latest = Path.Combine(gameDir, "logs", "latest.log");
        if (File.Exists(latest)) { texts.Add(ReadTail(latest, TailLines)); sources.Add(Loc.T("CrashAnalysis.006", "logs\\latest.log")); }

        var last = GameLog.Last;
        if (last is not null && SameDir(last.GameDir, gameDir))
        {
            var live = GameLog.Snapshot();
            if (live.Count > 0) { texts.Add(string.Join("\n", live.Skip(Math.Max(0, live.Count - 400)))); sources.Add(Loc.T("CrashAnalysis.006", Loc.T("CrashAnalysis.103"))); }
        }

        var all = string.Join("\n", texts);
        var findings = new List<CrashFinding>();
        void Add(string key, params object[] args) => findings.Add(new CrashFinding(Loc.T(key), Loc.T(Next(key), args)));
        string Lines(IEnumerable<string> xs, int max = 10)
        {
            var l = xs.Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => x.Length > 220 ? x[..220] + "…" : x).Distinct().Take(max).ToList();
            return l.Count == 0 ? "-" : string.Join("\n", l.Select(x => "• " + x));
        }
        bool Has(string pat) => Regex.IsMatch(all, pat, Opt);

        // ── 1. 啟動就失敗：記憶體設太大 ──
        if (Has(@"Could not reserve enough space|Invalid maximum heap size|Could not create the Java Virtual Machine|The specified size exceeds the maximum"))
            Add("CrashAnalysis.012");

        // ── 2. 記憶體不足 ──
        if (Has(@"java\.lang\.OutOfMemoryError|GC overhead limit exceeded|Java heap space"))
            Add("CrashAnalysis.010");

        // ── 3. Java 版本 ──
        if (Has(@"UnsupportedClassVersionError|compiled by a more recent version of the Java Runtime|requires Java \d+"))
        {
            string need = "?";
            var m = Regex.Match(all, @"class file version (\d+)", Opt);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var major) && major > 44) need = (major - 44).ToString();
            else if (Regex.Match(all, @"requires Java (\d+)", Opt) is { Success: true } m2) need = m2.Groups[1].Value;
            Add("CrashAnalysis.014", need);
        }
        if (Has(@"InaccessibleObjectException|module java\.base does not|Unable to make (?:field|method|constructor) [^\r\n]* accessible"))
            Add("CrashAnalysis.016");

        // ── 4. 前置模組／版本不合（Forge、NeoForge、Fabric、Quilt） ──
        var dep = new List<string>();
        foreach (Match m in Regex.Matches(all, @"Mod ID: '([^']+)', Requested by: '([^']+)', Expected range: '([^']*)', Actual version: '([^']*)'"))
        {
            var actual = m.Groups[4].Value;
            if (actual.Equals("[MISSING]", StringComparison.OrdinalIgnoreCase)) actual = Loc.T("CrashAnalysis.051");
            dep.Add(Loc.T("CrashAnalysis.050", m.Groups[2].Value, m.Groups[1].Value, m.Groups[3].Value, actual));
        }
        foreach (Match m in Regex.Matches(all, @"Mod [^\r\n]{1,80} requires [^\r\n]{1,120}(?:\r?\n\s*Currently, [^\r\n]{1,120})?"))
            dep.Add(m.Value.Replace("\r", "").Replace("\n", " "));
        bool fabric = Has(@"Some of your mods are incompatible|Incompatible mods found|Unmet dependency listing");
        if (fabric)
            foreach (Match m in Regex.Matches(all, @"(?m)^\s*-\s+(?:Install|Replace|Remove|Mod ')[^\r\n]{5,200}"))
                dep.Add(m.Value.Trim().TrimStart('-', ' '));
        if (dep.Count > 0 || fabric) Add("CrashAnalysis.018", Lines(dep));

        // ── 5. 重複模組 ──
        if (Has(@"DuplicateModsFoundException|Found duplicate mods|Duplicate mods? found"))
        {
            var d = Regex.Matches(all, @"Mod ID: '([^']+)' from mod files: ([^\r\n]+)").Select(x => x.Groups[1].Value + "：" + x.Groups[2].Value);
            Add("CrashAnalysis.020", Lines(d, 6));
        }

        // ── 6. Mixin 衝突 ──
        if (Has(@"MixinApplyError|InvalidMixinException|Mixin apply failed|MixinTransformerError|Critical injection failure|Mixin transformation of"))
        {
            var cfg = Regex.Matches(all, @"([\w\-.]+\.mixins?\.json)").Select(x => x.Groups[1].Value);
            Add("CrashAnalysis.022", Lines(cfg, 5));
        }

        // ── 7. 缺類別／方法不相容 ──
        var cnf = Regex.Match(all, @"java\.lang\.(?:NoClassDefFoundError|ClassNotFoundException):\s*([\w./$]+)", Opt);
        if (cnf.Success) Add("CrashAnalysis.024", cnf.Groups[1].Value.Replace('/', '.'));
        var nsm = Regex.Match(all, @"[^\r\n]*(?:NoSuchMethodError|NoSuchFieldError|AbstractMethodError|IncompatibleClassChangeError)[^\r\n]*");
        if (nsm.Success) Add("CrashAnalysis.026", Lines(new[] { nsm.Value }));

        // ── 8. 顯示卡／驅動／JVM 崩潰 ──
        if (Has(@"GLFW error|Failed to create window|pixel format not accelerated|GLFW_VERSION_UNAVAILABLE|Couldn't set pixel format|\b(?:atio6axx|atig6pxx|atioglxx|nvoglv64|nvoglv32|ig9icd64|ig75icd64|igxelpicd64|ig11icd64|amdvlk64)\.dll"))
            Add("CrashAnalysis.028");
        if (Has(@"A fatal error has been detected by the Java Runtime Environment"))
        {
            var fm = Regex.Match(all, @"Problematic frame:\s*\r?\n#\s+\S+\s+\[?([^\]+\r\n]+)");
            Add("CrashAnalysis.030", fm.Success ? fm.Groups[1].Value.Trim() : "?");
        }

        // ── 9. 檔案／函式庫問題 ──
        var zm = Regex.Match(all, @"java\.util\.zip\.ZipException|ZipError|zip END header not found|invalid LOC header|invalid CEN header|Not in GZIP format", Opt);
        if (zm.Success)
        {
            int s = Math.Max(0, zm.Index - 300), len = Math.Min(all.Length - s, 700);
            var jars = Regex.Matches(all.Substring(s, len), @"([\w\-.+]+\.jar)\b").Select(x => x.Groups[1].Value);
            Add("CrashAnalysis.032", Lines(jars, 3));
        }
        if (Has(@"UnsatisfiedLinkError|Failed to locate library|Failed to load library|Could not load native"))
            Add("CrashAnalysis.034");
        if (Has(@"No space left on device|not enough space on the disk|磁碟空間不足|磁碟空間不夠"))
            Add("CrashAnalysis.040");
        if (Has(@"AccessDeniedException|being used by another process|Access is denied|拒絕存取|另一個程序"))
            Add("CrashAnalysis.042");

        // ── 10. 模組載入失敗／設定檔 ──
        if (Has(@"Mod Loading has failed|ModLoadingException|Failed to load mod"))
        {
            var cause = Regex.Matches(all, @"Caused by: [^\r\n]+").Select(x => x.Value).Take(2);
            Add("CrashAnalysis.036", Lines(cause, 2));
        }
        if (Has(@"ParsingException|JsonSyntaxException|com\.electronwill\.nightconfig|Failed to (?:load|parse) config|Couldn't load config"))
        {
            var cp = Regex.Match(all, @"config[\\/][\w\-./\\ ]+\.(?:toml|json5?|cfg|properties|ya?ml)", Opt);
            Add("CrashAnalysis.038", cp.Success ? cp.Value : "-");
        }

        // ── 11. 崩潰報告的資訊（說明、可疑模組） ──
        if (crashText.Length > 0)
        {
            var dm = Regex.Match(crashText, @"Description:\s*([^\r\n]+)");
            if (dm.Success) Add("CrashAnalysis.044", dm.Groups[1].Value.Trim());
            var sm = Regex.Match(crashText, @"Suspected Mods?:\s*(?:\r?\n)?((?:[ \t]+[^\r\n]+\r?\n?)+|[^\r\n]+)");
            if (sm.Success)
            {
                var ls = sm.Groups[1].Value.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.Equals("None", StringComparison.OrdinalIgnoreCase) && !x.Equals("NONE", StringComparison.Ordinal));
                var shown = Lines(ls, 8);
                if (shown != "-") Add("CrashAnalysis.046", shown);
            }
        }

        bool strong = findings.Count > 0 && !findings.All(f => f.Title == Loc.T("CrashAnalysis.044") || f.Title == Loc.T("CrashAnalysis.046"));
        if (!strong) findings.Insert(0, new CrashFinding(Loc.T("CrashAnalysis.090"), Loc.T("CrashAnalysis.091")));

        // 關鍵錯誤行：優先取崩潰報告，其次整份文字；留最後 14 行
        var src = crashText.Length > 0 ? crashText : all;
        var keyList = Regex.Matches(src, @"(?m)^(?:Caused by: .*|Exception in thread .*|java\.lang\.\w+(?:Exception|Error)\b.*|.*\[(?:ERROR|FATAL)\].*)$")
            .Select(x => x.Value.Trim()).Select(x => x.Length > 300 ? x[..300] + "…" : x).Distinct().ToList();
        var keyLines = string.Join("\n", keyList.Skip(Math.Max(0, keyList.Count - 14)));

        return new CrashAnalysis(sources, findings, keyLines, crashFile, gameDir);
    }

    // 說明文字的 key 一律是「標題 key ＋ 1」
    static string Next(string key)
    {
        var i = key.LastIndexOf('.');
        return key[..(i + 1)] + (int.Parse(key[(i + 1)..]) + 1).ToString("000");
    }

    static bool SameDir(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static string? Newest(string dir, string pattern, DateTime? since)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var f = new DirectoryInfo(dir).EnumerateFiles(pattern).OrderByDescending(x => x.LastWriteTime).FirstOrDefault();
            if (f is null) return null;
            if (since is { } s && f.LastWriteTime < s.AddMinutes(-2)) return null;
            return f.FullName;
        }
        catch { return null; }
    }

    static string ReadHead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[Math.Min(fs.Length, MaxRead)];
            int n = fs.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, n);
        }
        catch { return ""; }
    }

    static string ReadTail(string path, int lines)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long start = Math.Max(0, fs.Length - MaxRead);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            int n = fs.Read(buf, 0, buf.Length);
            var all = Encoding.UTF8.GetString(buf, 0, n).Split('\n');
            return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)));
        }
        catch { return ""; }
    }
}
