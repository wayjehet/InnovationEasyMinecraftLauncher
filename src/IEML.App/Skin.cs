using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IEML.Core.Services;
namespace IEML.App;

public enum SkinFit { Fill, Cover, Contain }

/// 一個可以換圖的部位。Key 就是檔名（不含 .png）；States=true 時另外支援 Key_hover／Key_pressed／Key_disabled。
public sealed record SkinSlot(string Key, string Group, string Title, string Hint, bool States = false, bool Baked = false);

/// 每個部位的拉伸設定（存在 skin.json）：Slice＝九宮格邊距（來源圖的像素，0＝整張拉伸）、Pixel＝像素風（不平滑）。
public sealed class SkinOptions
{
    public int Slice { get; set; }
    public bool Pixel { get; set; }
}

/// 素材管理：圖片放在 %AppData%\InnovationEasyLauncher\Assets\（優先）或 exe 旁的 Assets\，檔名＝部位名.png。
/// 監看資料夾，檔案一變動所有畫面立刻更新（不用重開）。
public sealed class SkinManager
{
    public static SkinManager Instance { get; } = new();

    public static readonly (string Suffix, string Title)[] StateInfo =
    {
        ("_hover", Loc.T("Skin.001")), ("_pressed", Loc.T("Skin.002")), ("_disabled", Loc.T("Skin.003"))
    };

    public static readonly SkinSlot[] Slots =
    {
        new("background", Loc.T("Skin.004"), Loc.T("Common.089"), Loc.T("Skin.005")),
        new("logo", Loc.T("Skin.004"), Loc.T("Skin.006"), Loc.T("Skin.007")),
        new("avatar_frame", Loc.T("Skin.004"), Loc.T("Skin.008"), Loc.T("Skin.009")),

        new("panel_main", Loc.T("Skin.010"), Loc.T("Skin.011"), Loc.T("Skin.012")),
        new("card", Loc.T("Skin.010"), Loc.T("Skin.013"), Loc.T("Skin.014")),
        new("modal", Loc.T("Skin.010"), Loc.T("Skin.015"), Loc.T("Skin.016")),
        new("menu", Loc.T("Skin.010"), Loc.T("Skin.017"), Loc.T("Skin.018")),

        new("btn_primary", Loc.T("Skin.019"), Loc.T("Skin.020"), Loc.T("Skin.021"), States: true),
        new("btn_ghost", Loc.T("Skin.019"), Loc.T("Skin.022"), Loc.T("Skin.021"), States: true),
        new("btn_launch", Loc.T("Skin.019"), Loc.T("Skin.023"), Loc.T("Skin.024"), States: true, Baked: true),
        new("btn_instance_settings", Loc.T("Skin.019"), Loc.T("Common.072"), Loc.T("Skin.025"), States: true, Baked: true),
        new("btn_instance_pick", Loc.T("Skin.019"), Loc.T("Common.073"), Loc.T("Skin.025"), States: true, Baked: true),
        new("btn_settings", Loc.T("Skin.019"), Loc.T("Skin.026"), Loc.T("Skin.027"), States: true, Baked: true),
        new("btn_download", Loc.T("Skin.019"), Loc.T("Skin.028"), Loc.T("Skin.027"), States: true, Baked: true),
        new("btn_p2p", Loc.T("Skin.019"), Loc.T("Skin.029"), Loc.T("Skin.027"), States: true, Baked: true),
        new("btn_more", Loc.T("Skin.019"), Loc.T("Skin.030"), Loc.T("Skin.027"), States: true, Baked: true),
        new("btn_music", Loc.T("Skin.019"), Loc.T("Skin.031"), Loc.T("Skin.027"), States: true, Baked: true),

        new("input", Loc.T("Skin.032"), Loc.T("Skin.033"), Loc.T("Skin.034")),
        new("dropdown", Loc.T("Skin.032"), Loc.T("Skin.035"), Loc.T("Skin.036")),
        new("tab", Loc.T("Skin.032"), Loc.T("Skin.037"), Loc.T("Skin.036")),
        new("tab_selected", Loc.T("Skin.032"), Loc.T("Skin.038"), Loc.T("Skin.036")),
        new("progress_track", Loc.T("Skin.032"), Loc.T("Skin.039"), Loc.T("Skin.036")),
        new("progress_fill", Loc.T("Skin.032"), Loc.T("Skin.040"), Loc.T("Skin.041")),
    };

    const long MaxFile = 20L * 1024 * 1024;
    static string Dir => ArtAssets.UserDir;
    static string OptionsPath => Path.Combine(Dir, "skin.json");

    readonly Dictionary<string, BitmapSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SkinMedia?> _media = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Failed = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, SkinOptions> _opts = new(StringComparer.OrdinalIgnoreCase);
    FileSystemWatcher? _watcher;
    DispatcherTimer? _debounce;
    DateTime _muteUntil;

    /// 圖片或設定變動時觸發（一定在 UI 執行緒）。
    public event Action? Changed;

    // ---------- 名稱 ----------
    public static string Normalize(string key)
    {
        key = key.Trim();
        foreach (var (ext, _) in ArtAssets.MediaExts)
            if (key.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return key[..^ext.Length];
        return key;
    }

    /// 是不是支援的素材檔名（.png／.gif／.webp／.mp4／.webm）。
    public static bool IsMediaFile(string fileName) => ArtAssets.MediaExts.Any(e => fileName.EndsWith(e.Ext, StringComparison.OrdinalIgnoreCase));

    public static string BaseKey(string key)
    {
        key = Normalize(key);
        foreach (var (suffix, _) in StateInfo)
            if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return key[..^suffix.Length];
        return key;
    }

    public static bool IsKnown(string key)
    {
        key = Normalize(key);
        var b = BaseKey(key);
        var slot = Slots.FirstOrDefault(s => s.Key.Equals(b, StringComparison.OrdinalIgnoreCase));
        if (slot is null) return false;
        return b.Equals(key, StringComparison.OrdinalIgnoreCase) || slot.States;
    }

    // ---------- 讀取 ----------
    public BitmapSource? Get(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        key = Normalize(key);
        if (_cache.TryGetValue(key, out var v)) return v;
        var bi = ArtAssets.Load(key + ".png");
        _cache[key] = bi;
        return bi;
    }

    /// 這個部位的「畫面用」素材（靜態圖／動圖／影片）；沒有回傳 null。快取到下次 Reload。
    public SkinMedia? GetMedia(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        key = Normalize(key);
        if (_media.TryGetValue(key, out var m)) return m;
        var f = ArtAssets.Resolve(key);
        SkinMedia? made = null;
        try
        {
            if (f is { } ff)
                made = ff.Kind switch
                {
                    MediaKind.Video => new VideoMedia(ff.Path),
                    MediaKind.Animated => new AnimatedMedia(ff.Path),
                    _ => Get(key) is { } img ? new StillMedia(img) : null,
                };
        }
        catch { made = null; }
        _media[key] = made;
        return made;
    }

    /// 有沒有這個部位的素材（含影片；不會建立播放器）。
    public bool Has(string key) => ArtAssets.Resolve(key) is not null;

    /// 使用者自己放的檔（任一種格式）；沒有回傳 null。
    public string? UserFile(string key)
    {
        key = Normalize(key);
        foreach (var (ext, _) in ArtAssets.MediaExts)
        {
            var p = Path.Combine(Dir, key + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public bool HasUserFile(string key) => UserFile(key) is not null;

    public static bool IsFailed(string path) { lock (Failed) return Failed.Contains(path); }

    /// 這個檔解不開／播不了：記下來，之後找素材會跳過它（退回下一層或預設樣式）。
    public void MarkFailed(string path)
    {
        lock (Failed) Failed.Add(path);
        Application.Current?.Dispatcher.BeginInvoke(() => ReloadCore());
    }

    /// 放開所有動圖計時器與影片檔（要刪除或覆蓋素材檔之前呼叫，否則影片檔會被鎖住）。
    public void ReleaseMedia()
    {
        foreach (var m in _media.Values) { try { m?.Dispose(); } catch { } }
        _media.Clear();
    }

    /// 拉伸設定：使用者的 skin.json ＞（使用者自己有放這個部位的圖就不套資源包設定）＞ 提供這個部位圖片的資源包 ＞ 預設。
    public SkinOptions Options(string key)
    {
        var b = BaseKey(key);
        if (_opts.TryGetValue(b, out var o)) return o;
        if (HasUserFile(b)) return new SkinOptions();
        return ThemePackManager.Instance.OptionsFor(b) ?? new SkinOptions();
    }

    // ---------- 變更 ----------
    public void Start()
    {
        LoadOptions();
        ThemePackManager.Instance.Changed -= Reload;   // 資源包匯入／啟用／排序／移除 → 立刻重繪
        ThemePackManager.Instance.Changed += Reload;
        try
        {
            Directory.CreateDirectory(Dir);
            _watcher = new FileSystemWatcher(Dir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler h = (_, _) => Kick();
            _watcher.Changed += h; _watcher.Created += h; _watcher.Deleted += h;
            _watcher.Renamed += (_, _) => Kick();
        }
        catch { /* 監看失敗就退回「重開才生效」 */ }
    }

    void Kick()
    {
        if (DateTime.UtcNow < _muteUntil) return;
        var d = Application.Current?.Dispatcher;
        d?.BeginInvoke(() =>
        {
            _debounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _debounce.Tick -= OnDebounce;
            _debounce.Tick += OnDebounce;
            _debounce.Stop();
            _debounce.Start();
        });
    }

    void OnDebounce(object? s, EventArgs e) { _debounce?.Stop(); Reload(); }

    void Mute() => _muteUntil = DateTime.UtcNow.AddMilliseconds(900);

    public void Reload()
    {
        lock (Failed) Failed.Clear();
        ReloadCore();
    }

    void ReloadCore()
    {
        ReleaseMedia();
        _cache.Clear();
        LoadOptions();
        Changed?.Invoke();
    }

    void LoadOptions()
    {
        try
        {
            var d = File.Exists(OptionsPath)
                ? JsonSerializer.Deserialize<Dictionary<string, SkinOptions>>(File.ReadAllText(OptionsPath))
                : null;
            _opts = new Dictionary<string, SkinOptions>(d ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        catch { _opts = new Dictionary<string, SkinOptions>(StringComparer.OrdinalIgnoreCase); }
    }

    public void SetOptions(string key, int slice, bool pixel)
    {
        var b = BaseKey(key);
        if (slice <= 0 && !pixel) _opts.Remove(b);
        else _opts[b] = new SkinOptions { Slice = Math.Clamp(slice, 0, 2048), Pixel = pixel };
        Directory.CreateDirectory(Dir);
        File.WriteAllText(OptionsPath, JsonSerializer.Serialize(_opts, new JsonSerializerOptions { WriteIndented = true }));
        Mute();
        Reload();
    }

    const long MaxVideo = 100L * 1024 * 1024;

    /// 把圖放進素材資料夾：png／jpg／bmp 轉成 PNG；gif／webp／mp4／webm 原樣複製（動圖、循環影片）。
    public void Import(string key, string sourcePath)
    {
        key = Normalize(key);
        if (!IsKnown(key)) throw new ArgumentException(Loc.T("Skin.042") + key);
        var fi = new FileInfo(sourcePath);
        if (!fi.Exists) throw new FileNotFoundException(Loc.T("Common.090"), sourcePath);
        var ext = fi.Extension.ToLowerInvariant();
        bool video = ext is ".mp4" or ".webm", anim = ext is ".gif" or ".webp";

        if (video || anim)
        {
            if (fi.Length > (video ? MaxVideo : MaxFile)) throw new InvalidDataException(video ? Loc.T("Skin.048", MaxVideo / 1024 / 1024) : Loc.T("Skin.043"));
            if (!SkinMediaDecoder.SignatureOk(sourcePath)) throw new InvalidDataException(Loc.T("Skin.049", ext));
            if (anim && SkinMediaDecoder.Check(sourcePath) is { } err) throw new InvalidDataException(err);
            ReleaseMedia();   // 影片檔播放中會被鎖住
            Directory.CreateDirectory(Dir);
            RemoveUserFiles(key);
            var dst = Path.Combine(Dir, key + ext);
            var part = dst + ".part";
            try { File.Copy(sourcePath, part, true); File.Move(part, dst, true); }
            catch { try { File.Delete(part); } catch { } throw; }
            Mute();
            Reload();
            return;
        }

        if (fi.Length > MaxFile) throw new InvalidDataException(Loc.T("Skin.043"));
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.UriSource = new Uri(sourcePath);
        bi.EndInit();
        bi.Freeze();
        if (bi.PixelWidth > 8192 || bi.PixelHeight > 8192) throw new InvalidDataException(Loc.T("Skin.044"));

        ReleaseMedia();
        Directory.CreateDirectory(Dir);
        RemoveUserFiles(key);
        var dest = Path.Combine(Dir, key + ".png");
        var tmp = dest + ".part";
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bi));
        try
        {
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, dest, true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
        Mute();
        Reload();
    }

    /// 刪掉這個部位使用者放的所有格式（換圖時避免新舊並存）。
    void RemoveUserFiles(string key)
    {
        foreach (var (ext, _) in ArtAssets.MediaExts)
        {
            var p = Path.Combine(Dir, key + ext);
            if (File.Exists(p)) File.Delete(p);
        }
    }

    public void Clear(string key)
    {
        ReleaseMedia();
        RemoveUserFiles(Normalize(key));
        Mute();
        Reload();
    }

    public void ClearAll()
    {
        if (Directory.Exists(Dir))
        {
            ReleaseMedia();
            foreach (var f in Directory.EnumerateFiles(Dir).ToList())
                if (IsMediaFile(f) && IsKnown(Path.GetFileNameWithoutExtension(f))) File.Delete(f);
            if (File.Exists(OptionsPath)) File.Delete(OptionsPath);
        }
        Mute();
        Reload();
    }

    // ---------- 素材包（zip）：方便分享 ----------
    public int ExportPack(string zipPath)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        int n = 0;
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        if (Directory.Exists(Dir))
        {
            foreach (var f in Directory.EnumerateFiles(Dir))
            {
                if (!IsMediaFile(f)) continue;
                var k = Path.GetFileNameWithoutExtension(f);
                if (!IsKnown(k)) continue;
                z.CreateEntryFromFile(f, Path.GetFileName(f)); n++;
            }
            if (File.Exists(OptionsPath)) z.CreateEntryFromFile(OptionsPath, "skin.json");
        }
        return n;
    }

    /// 只接受「根目錄、檔名是已知部位的 png」與 skin.json；其他一律略過（也就不可能有路徑穿越）。
    public int ImportPack(string zipPath)
    {
        int n = 0;
        long total = 0;
        ReleaseMedia();
        Directory.CreateDirectory(Dir);
        using var z = ZipFile.OpenRead(zipPath);
        foreach (var e in z.Entries)
        {
            bool vid = e.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".webm", StringComparison.OrdinalIgnoreCase);
            if (e.FullName != e.Name || e.Length == 0 || e.Length > (vid ? MaxVideo : MaxFile)) continue;
            bool json = e.Name.Equals("skin.json", StringComparison.OrdinalIgnoreCase);
            bool png = IsMediaFile(e.Name) && IsKnown(Path.GetFileNameWithoutExtension(e.Name));
            if (!json && !png) continue;
            total += e.Length;
            if (total > 200L * 1024 * 1024) throw new InvalidDataException(Loc.T("Skin.045"));
            var dest = Path.Combine(Dir, json ? "skin.json" : e.Name);
            var tmp = dest + ".part";
            try { e.ExtractToFile(tmp, true); File.Move(tmp, dest, true); }
            catch { try { File.Delete(tmp); } catch { } throw; }
            n++;
        }
        ReleaseMedia();
        Mute();
        Reload();
        return n;
    }
}

/// 已解析好的素材（靜態圖／動圖／影片，含九宮格切片），負責實際繪製。
internal sealed class SkinSurface
{
    readonly SkinFit _fit;
    readonly int _sliceReq;
    readonly Dictionary<BitmapSource, BitmapSource[]> _parts = new();   // 每一格各自的九宮格切片（動圖會用到多格）
    public SkinMedia Media { get; }
    public bool Pixel { get; }

    SkinSurface(SkinMedia media, SkinFit fit, int slice, bool pixel)
    {
        Media = media; _fit = fit; _sliceReq = slice; Pixel = pixel;
    }

    /// state 圖不存在時退回原圖（沒有「滑過」圖就一直用一般圖）。
    public static SkinSurface? Resolve(string? slot, string? state, SkinFit fit)
    {
        if (string.IsNullOrWhiteSpace(slot)) return null;
        slot = SkinManager.Normalize(slot);
        var sm = SkinManager.Instance;
        var media = string.IsNullOrEmpty(state) ? null : sm.GetMedia(slot + state);
        media ??= sm.GetMedia(slot);
        if (media is null) return null;
        var o = sm.Options(slot);
        return new SkinSurface(media, fit, o.Slice, o.Pixel);
    }

    BitmapSource[]? PartsFor(BitmapSource img)
    {
        if (_sliceReq <= 0 || _fit != SkinFit.Fill) return null;
        if (_parts.TryGetValue(img, out var cached)) return cached;
        int pw = img.PixelWidth, ph = img.PixelHeight;
        int s = Math.Min(_sliceReq, (Math.Min(pw, ph) - 1) / 2);
        if (s <= 0) return null;
        int[] xs = { 0, s, pw - s, pw }, ys = { 0, s, ph - s, ph };
        var parts = new BitmapSource[9];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                var cb = new CroppedBitmap(img, new Int32Rect(xs[c], ys[r], xs[c + 1] - xs[c], ys[r + 1] - ys[r]));
                cb.Freeze();
                parts[r * 3 + c] = cb;
            }
        if (_parts.Count > 8) _parts.Clear();   // 動圖格數多時別讓快取無限長大
        _parts[img] = parts;
        return parts;
    }

    public void Draw(DrawingContext dc, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;

        // 影片：用 MediaPlayer 畫（不支援九宮格，只有 Fill／Cover／Contain）
        if (Media.Player is { } player)
        {
            double vw = player.NaturalVideoWidth, vh = player.NaturalVideoHeight;
            if (vw <= 0 || vh <= 0) return;   // 還沒開好；MediaOpened 之後會通知重畫
            Rect r = FitRect(vw, vh, size, out bool clip);
            if (clip) dc.PushClip(new RectangleGeometry(new Rect(0, 0, size.Width, size.Height)));
            dc.DrawVideo(player, r);
            if (clip) dc.Pop();
            return;
        }

        var img = Media.Frame;
        if (img is null) return;   // 動圖還在背景解碼
        var parts = PartsFor(img);
        if (parts is not null)
        {
            int s = Math.Min(_sliceReq, (Math.Min(img.PixelWidth, img.PixelHeight) - 1) / 2);
            double k = img.PixelWidth > 0 ? img.Width / img.PixelWidth : 1;   // 每個像素佔幾個 DIP
            double d = Math.Min(s * k, Math.Min(size.Width, size.Height) / 2);
            double[] dx = { 0, d, size.Width - d, size.Width }, dy = { 0, d, size.Height - d, size.Height };
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                {
                    double w = dx[c + 1] - dx[c], h = dy[r + 1] - dy[r];
                    if (w > 0 && h > 0) dc.DrawImage(parts[r * 3 + c], new Rect(dx[c], dy[r], w, h));
                }
            return;
        }
        Rect rect = FitRect(img.Width, img.Height, size, out bool needClip);
        if (needClip) dc.PushClip(new RectangleGeometry(new Rect(0, 0, size.Width, size.Height)));
        dc.DrawImage(img, rect);
        if (needClip) dc.Pop();
    }

    Rect FitRect(double iw, double ih, Size size, out bool clip)
    {
        clip = false;
        switch (_fit)
        {
            case SkinFit.Cover:
            {
                double sc = Math.Max(size.Width / iw, size.Height / ih), w = iw * sc, h = ih * sc;
                clip = true;
                return new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h);
            }
            case SkinFit.Contain:
            {
                double sc = Math.Min(size.Width / iw, size.Height / ih), w = iw * sc, h = ih * sc;
                return new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h);
            }
            default:
                return new Rect(0, 0, size.Width, size.Height);
        }
    }
}

/// 可以直接取代 Border：有 Slot 對應的圖就畫圖（取代底色與邊框），沒有就畫原本的 Border 樣子。
/// State 可由模板觸發器設成 _hover／_pressed／_disabled。HasImage 可給模板判斷要不要隱藏程式畫的文字。
public class SkinBorder : Border
{
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(string), typeof(SkinBorder), new PropertyMetadata(null, OnSkinChanged));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(string), typeof(SkinBorder), new PropertyMetadata("", OnSkinChanged));
    public static readonly DependencyProperty FitProperty = DependencyProperty.Register(
        nameof(Fit), typeof(SkinFit), typeof(SkinBorder), new PropertyMetadata(SkinFit.Fill, OnSkinChanged));
    static readonly DependencyPropertyKey HasImagePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasImage), typeof(bool), typeof(SkinBorder), new PropertyMetadata(false));
    public static readonly DependencyProperty HasImageProperty = HasImagePropertyKey.DependencyProperty;

    public string? Slot { get => (string?)GetValue(SlotProperty); set => SetValue(SlotProperty, value); }
    public string? State { get => (string?)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public SkinFit Fit { get => (SkinFit)GetValue(FitProperty); set => SetValue(FitProperty, value); }
    public bool HasImage => (bool)GetValue(HasImageProperty);

    SkinSurface? _surface;
    SkinMedia? _attached;

    public SkinBorder()
    {
        Loaded += (_, _) =>
        {
            SkinManager.Instance.Changed -= Refresh;
            SkinManager.Instance.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => { SkinManager.Instance.Changed -= Refresh; DetachMedia(); };
    }

    void DetachMedia()
    {
        if (_attached is not null) { _attached.Changed -= OnMediaFrame; _attached = null; }
    }

    void OnMediaFrame() => InvalidateVisual();

    static void OnSkinChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SkinBorder)d).Refresh();

    void Refresh()
    {
        DetachMedia();
        _surface = SkinSurface.Resolve(Slot, State, Fit);
        if (_surface is not null && IsLoaded) { _attached = _surface.Media; _attached.Changed += OnMediaFrame; }   // 有人看才會跑動畫／播影片
        SetValue(HasImagePropertyKey, _surface is not null);
        RenderOptions.SetBitmapScalingMode(this, _surface?.Pixel == true ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Unspecified);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_surface is not null) _surface.Draw(dc, new Size(ActualWidth, ActualHeight));
        else base.OnRender(dc);
    }
}

/// 模板用：這顆按鈕是用 ArtProps.File 指定「圖上已畫好文字」的圖，而且圖存在 → 隱藏程式畫的文字／裝飾。
public sealed class HideWhenBakedConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length > 1 && values[0] is string s && !string.IsNullOrEmpty(s) && values[1] is true
            ? Visibility.Collapsed : Visibility.Visible;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
