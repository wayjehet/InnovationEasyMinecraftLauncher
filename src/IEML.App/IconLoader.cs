using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IEML.Core.Services;
namespace IEML.App;

/// 搜尋結果的圖示。Image 上這樣用：local:IconLoader.Url="{Binding IconUrl}"
/// 背景下載、存到 %AppData%\InnovationEasyLauncher\cache\icons；WPF 讀不了的格式（Modrinth 常見的 WebP）改用 SkiaSharp 轉成 PNG。
public static class IconLoader
{
    public static readonly DependencyProperty UrlProperty =
        DependencyProperty.RegisterAttached("Url", typeof(string), typeof(IconLoader), new PropertyMetadata(null, OnUrlChanged));
    public static string? GetUrl(DependencyObject d) => (string?)d.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject d, string? v) => d.SetValue(UrlProperty, v);

    static readonly HttpClient Http = CreateHttp();
    static readonly ConcurrentDictionary<string, ImageSource> Mem = new();
    static readonly SemaphoreSlim Gate = new(6);
    static string CacheDir => Path.Combine(AppPaths.Root, "cache", "icons");

    static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("InnovationEasyLauncher/1.0");
        return c;
    }

    static async void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image img) return;
        img.Source = null;
        var url = e.NewValue as string;
        if (string.IsNullOrWhiteSpace(url)) return;
        if (Mem.TryGetValue(url, out var cached)) { img.Source = cached; return; }
        ImageSource? src = null;
        try { src = await Task.Run(() => LoadAsync(url)); } catch { /* 載不到就不顯示圖示 */ }
        if (src is not null && GetUrl(img) == url) img.Source = src;
    }

    static async Task<ImageSource?> LoadAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        try { DownloadPolicy.Require(uri); } catch { return null; }   // 只從白名單網域（Modrinth／CurseForge 的 CDN）取圖
        var file = Path.Combine(CacheDir, Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(url))) + ".bin");
        byte[]? bytes = null;
        try { if (File.Exists(file)) bytes = await File.ReadAllBytesAsync(file); } catch { }
        if (bytes is null)
        {
            await Gate.WaitAsync();
            try { bytes = await Http.GetByteArrayAsync(uri); }
            catch { return null; }
            finally { Gate.Release(); }
            if (bytes.Length > 5_000_000) return null;
            try { Directory.CreateDirectory(CacheDir); await File.WriteAllBytesAsync(file, bytes); } catch { }
        }
        var img = Decode(bytes);
        if (img is not null) Mem[url] = img;
        return img;
    }

    static ImageSource? Decode(byte[] bytes)
    {
        var bi = TryWpf(bytes);
        if (bi is not null) return bi;
        try
        {
            using var bmp = SkiaSharp.SKBitmap.Decode(bytes);
            if (bmp is null) return null;
            using var image = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            return TryWpf(data.ToArray());
        }
        catch { return null; }
    }

    static BitmapSource? TryWpf(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms; bi.DecodePixelWidth = 96;
            bi.CacheOption = BitmapCacheOption.OnLoad; bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.EndInit(); bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}
