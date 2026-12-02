using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IEML.Core.Services;
using SkiaSharp;
namespace IEML.App;

/// 素材種類：靜態圖（PNG）、動態圖（GIF／動態 WebP）、循環影片（MP4／WebM）。
public enum MediaKind { Image, Animated, Video }

/// 找到的素材檔。
public readonly record struct ArtFile(string Path, MediaKind Kind);

/// 動畫的全域暫停（視窗最小化或看不到時暫停，省 CPU／GPU）。
public static class SkinMotion
{
    static bool _paused;
    public static bool Paused
    {
        get => _paused;
        set { if (_paused == value) return; _paused = value; PausedChanged?.Invoke(); }
    }
    public static event Action? PausedChanged;

    public static void Attach(Window w)
    {
        void Upd() => Paused = w.WindowState == WindowState.Minimized || !w.IsVisible;
        w.StateChanged += (_, _) => Upd();
        w.IsVisibleChanged += (_, _) => Upd();
    }
}

/// 一個部位目前要畫的內容。有人訂閱 Changed（＝畫面上正在用）才會跑動畫／播放影片。
public abstract class SkinMedia : IDisposable
{
    Action? _changed;
    public event Action? Changed
    {
        add { _changed += value; ListenersChanged(); }
        remove { _changed -= value; ListenersChanged(); }
    }
    protected bool HasListeners => _changed is not null;
    protected void RaiseChanged() => _changed?.Invoke();
    protected virtual void ListenersChanged() { }

    /// 目前這一格（影片或還沒解碼完＝null）。
    public abstract BitmapSource? Frame { get; }
    /// 影片才有。
    public virtual MediaPlayer? Player => null;
    public virtual void Dispose() { }
}

sealed class StillMedia : SkinMedia
{
    readonly BitmapSource _img;
    public StillMedia(BitmapSource img) { _img = img; }
    public override BitmapSource? Frame => _img;
}

/// GIF／動態 WebP：背景執行緒解碼成完整的每一格，再用計時器輪播。
public sealed class AnimatedMedia : SkinMedia
{
    readonly string _path;
    readonly DispatcherTimer _timer;
    BitmapSource[]? _frames;
    int[] _delays = Array.Empty<int>();
    int _i;
    bool _disposed;

    public AnimatedMedia(string path)
    {
        _path = path;
        var disp = Application.Current.Dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Render, disp);
        _timer.Tick += (_, _) => { _timer.Stop(); if (_frames is null) return; _i = (_i + 1) % _frames.Length; RaiseChanged(); Schedule(); };
        SkinMotion.PausedChanged += Schedule;
        Task.Run(() => SkinMediaDecoder.TryDecode(path)).ContinueWith(t =>
        {
            var r = t.IsCompletedSuccessfully ? t.Result : null;
            disp.BeginInvoke(() => OnDecoded(r));
        });
    }

    void OnDecoded((BitmapSource[] Frames, int[] Delays)? r)
    {
        if (_disposed) return;
        if (r is null) { SkinManager.Instance.MarkFailed(_path); return; }   // 解不開：退回下一層／預設樣式
        _frames = r.Value.Frames; _delays = r.Value.Delays; _i = 0;
        RaiseChanged();
        Schedule();
    }

    protected override void ListenersChanged() => Schedule();

    void Schedule()
    {
        _timer.Stop();
        if (_disposed || _frames is null || _frames.Length <= 1 || !HasListeners || SkinMotion.Paused) return;
        _timer.Interval = TimeSpan.FromMilliseconds(_delays[_i]);
        _timer.Start();
    }

    public override BitmapSource? Frame => _frames?[_i];

    public override void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        SkinMotion.PausedChanged -= Schedule;
    }
}

/// MP4／WebM：用 WPF 的 MediaPlayer 靜音循環播放（編碼要是 Windows 認得的，建議 H.264 MP4；WebM 要系統裝有解碼器）。
public sealed class VideoMedia : SkinMedia
{
    readonly string _path;
    MediaPlayer? _p;
    bool _failed, _disposed;

    public VideoMedia(string path)
    {
        _path = path;
        SkinMotion.PausedChanged += Sync;
    }

    public override BitmapSource? Frame => null;
    public override MediaPlayer? Player => _p;
    protected override void ListenersChanged() => Sync();

    void Sync()
    {
        if (_disposed || _failed) return;
        bool want = HasListeners && !SkinMotion.Paused;
        if (want) { Ensure(); _p?.Play(); }
        else _p?.Pause();
    }

    void Ensure()
    {
        if (_p is not null) return;
        var p = new MediaPlayer { IsMuted = true, Volume = 0 };
        p.MediaOpened += (_, _) => RaiseChanged();   // 知道影片尺寸了，通知畫面重畫一次
        p.MediaEnded += (_, _) => { p.Position = TimeSpan.Zero; p.Play(); };
        p.MediaFailed += (_, _) => { _failed = true; SkinManager.Instance.MarkFailed(_path); };
        _p = p;
        p.Open(new Uri(_path));
    }

    public override void Dispose()
    {
        _disposed = true;
        SkinMotion.PausedChanged -= Sync;
        try { _p?.Close(); } catch { }
        _p = null;
    }
}

/// 用 SkiaSharp 解 GIF／WebP（含動態）。
internal static class SkinMediaDecoder
{
    public const long MaxBudgetBytes = 128L * 1024 * 1024;   // 所有格解開後的總記憶體上限
    public const int MaxFrames = 600;
    public const int MaxSide = 8192;

    /// 匯入前檢查：回傳錯誤訊息，null＝可以用。
    public static string? Check(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec is null) return Loc.T("Skin.047");
            int w = codec.Info.Width, h = codec.Info.Height, n = Math.Max(1, codec.FrameCount);
            if (w <= 0 || h <= 0 || w > MaxSide || h > MaxSide) return Loc.T("Skin.044");
            if (n > MaxFrames || (long)w * h * 4 * n > MaxBudgetBytes) return Loc.T("Skin.046", n, w, h);
            return null;
        }
        catch { return Loc.T("Skin.047"); }
    }

    public static (BitmapSource[] Frames, int[] Delays)? TryDecode(string path)
    {
        try
        {
            if (Check(path) is not null) return null;
            using var codec = SKCodec.Create(path);
            if (codec is null) return null;
            int w = codec.Info.Width, h = codec.Info.Height, n = Math.Max(1, codec.FrameCount);
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            var fi = n > 1 ? codec.FrameInfo : Array.Empty<SKCodecFrameInfo>();
            using var bmp = new SKBitmap(info);
            int stride = bmp.RowBytes, len = stride * h;
            IntPtr ptr = bmp.GetPixels();
            var raw = new byte[n][];
            var frames = new BitmapSource[n];
            var delays = new int[n];
            for (int i = 0; i < n; i++)
            {
                int req = n > 1 ? fi[i].RequiredFrame : -1;
                SKCodecOptions opt;
                if (req >= 0) { Marshal.Copy(raw[req], 0, ptr, len); opt = new SKCodecOptions(i, req); }
                else { bmp.Erase(SKColors.Transparent); opt = new SKCodecOptions(i); }
                var res = codec.GetPixels(info, ptr, stride, opt);
                if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput) return null;
                var bytes = new byte[len];
                Marshal.Copy(ptr, bytes, 0, len);
                raw[i] = bytes;
                var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bytes, stride);
                bs.Freeze();
                frames[i] = bs;
                int d = n > 1 ? fi[i].Duration : 0;
                delays[i] = d <= 10 ? 100 : Math.Max(20, d);   // 跟瀏覽器一樣：太短的當 100ms
            }
            return (frames, delays);
        }
        catch { return null; }
    }

    /// 只取第一格（縮圖、標誌這類不會動的地方用）。
    public static BitmapSource? FirstFrame(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec is null) return null;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0 || w > MaxSide || h > MaxSide) return null;
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bmp = new SKBitmap(info);
            var res = codec.GetPixels(info, bmp.GetPixels(), bmp.RowBytes, new SKCodecOptions(0));
            if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput) return null;
            var bytes = new byte[bmp.RowBytes * h];
            Marshal.Copy(bmp.GetPixels(), bytes, 0, bytes.Length);
            var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bytes, bmp.RowBytes);
            bs.Freeze();
            return bs;
        }
        catch { return null; }
    }

    // ---- 檔頭檢查（擋掉改副檔名的假檔）----
    public static bool SignatureOk(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[12];
            int n = fs.Read(b, 0, 12);
            if (n < 12) return false;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext switch
            {
                ".gif" => b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8',
                ".webp" => b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P',
                ".mp4" => b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p',
                ".webm" => b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3,
                _ => true,
            };
        }
        catch { return false; }
    }
}
