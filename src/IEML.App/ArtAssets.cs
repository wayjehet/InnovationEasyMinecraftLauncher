using System.IO;
using System.Linq;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using IEML.Core.Services;
namespace IEML.App;

public static class AppInfo
{
    public const string Repo = "https://github.com/wayjehet/InnovationEasyMinecraftLauncher";
    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
            var i = v.IndexOf('+');
            return i > 0 ? v[..i] : v;
        }
    }
}

/// 素材（電繪）載入順序：使用者自己的 %AppData%\InnovationEasyLauncher\Assets ＞ 啟用中的資源包（ThemePacks）＞ exe 旁邊的 Assets；找不到回傳 null（介面會退回預設樣式）。
/// 每一層裡，同一個部位可以是 .mp4／.webm（循環影片）、.gif／.webp（動態圖）或 .png，優先順序也是這樣。
public static class ArtAssets
{
    public static string UserDir => Path.Combine(AppPaths.Root, "Assets");

    /// 支援的素材格式（同一層內依這個順序找）。
    public static readonly (string Ext, MediaKind Kind)[] MediaExts =
    {
        (".mp4", MediaKind.Video), (".webm", MediaKind.Video),
        (".gif", MediaKind.Animated), (".webp", MediaKind.Animated),
        (".png", MediaKind.Image),
    };

    public static bool IsMediaName(string name) => MediaExts.Any(e => name.EndsWith(e.Ext, StringComparison.OrdinalIgnoreCase));

    public static string StripExt(string name)
    {
        foreach (var (e, _) in MediaExts)
            if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return name[..^e.Length];
        return name;
    }

    /// 找部位素材（key 可帶或不帶副檔名）。allowVideo=false 時略過影片（靜態用途：縮圖、標誌）。
    public static ArtFile? Resolve(string key, bool allowVideo = true)
    {
        key = StripExt(key.Trim());
        foreach (var (ext, kind) in MediaExts)
        {
            if (kind == MediaKind.Video && !allowVideo) continue;
            var p = Path.Combine(UserDir, key + ext);
            if (File.Exists(p) && !SkinManager.IsFailed(p)) return new ArtFile(p, kind);
        }
        if (ThemePackManager.Instance.FindMedia(key, allowVideo) is { } packed) return packed;
        foreach (var (ext, kind) in MediaExts)
        {
            if (kind == MediaKind.Video && !allowVideo) continue;
            var p = Path.Combine(AppContext.BaseDirectory, "Assets", key + ext);
            if (File.Exists(p) && !SkinManager.IsFailed(p)) return new ArtFile(p, kind);
        }
        return null;
    }

    public static string? Find(string name)
    {
        var user = Path.Combine(UserDir, name);
        if (File.Exists(user)) return user;
        if (ThemePackManager.Instance.Find(name) is { } packed) return packed;
        var local = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        return File.Exists(local) ? local : null;
    }

    /// 靜態載入：PNG 直接讀、動圖取第一格、影片略過（回傳 null）。
    public static BitmapSource? Load(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Resolve(name, allowVideo: false) is not { } f) return null;
        if (f.Kind == MediaKind.Animated) return SkinMediaDecoder.FirstFrame(f.Path);
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;   // 讀完就放開檔案，不會鎖住
            bi.UriSource = new Uri(f.Path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}

/// XAML 用：{Binding Converter={StaticResource Asset}, ConverterParameter=background.png}
public class AssetConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ArtAssets.Load(parameter as string ?? value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// 附加屬性：local:ArtProps.File="btn_launch.png"（指定這個按鈕要用哪張圖）
public static class ArtProps
{
    public static readonly DependencyProperty FileProperty =
        DependencyProperty.RegisterAttached("File", typeof(string), typeof(ArtProps), new PropertyMetadata(null));
    public static string? GetFile(DependencyObject d) => (string?)d.GetValue(FileProperty);
    public static void SetFile(DependencyObject d, string? v) => d.SetValue(FileProperty, v);
}
