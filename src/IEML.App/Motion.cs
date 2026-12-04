using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace IEML.App;

/// 集中的動畫小工具。時間與距離都在這裡改；系統開「減少動畫」時一律跳過。
public static class Motion
{
    public const int PageMs = 250, PageOutMs = 140;
    public const double PageSlide = 14;
    static bool Enabled => SystemParameters.ClientAreaAnimation;
    internal enum Ease { None, CubicIn, CubicOut, SineInOut }
    readonly record struct AnimationKey(int DurationMs, Ease Easing, bool AutoReverse = false, bool RepeatForever = false);
    static readonly Dictionary<AnimationKey, DoubleAnimation> AnimationCache = new();
    static readonly Dictionary<int, RectAnimation> RectAnimationCache = new();
    static readonly Dictionary<int, DoubleAnimationUsingKeyFrames> ToastCache = new();
    static bool _prewarmed;

    /// 建立並凍結常用動畫範本；播放時複製範本，避免各個 UI 元件共用可變動畫時鐘。
    public static void Prewarm()
    {
        if (_prewarmed) return;
        foreach (var duration in new[] { 140, 160, 180, 200, 220, 250, 280, 300 })
            GetTemplate(new AnimationKey(duration, Ease.CubicOut));
        GetTemplate(new AnimationKey(140, Ease.CubicIn));
        GetTemplate(new AnimationKey(2200, Ease.SineInOut, AutoReverse: true, RepeatForever: true));
        GetRectTemplate(440);
        GetToastTemplate(2200);
        GetToastTemplate(4500);
        _prewarmed = true;
    }

    internal static DoubleAnimation GetAnimation(double from, double to, int durationMs, Ease easing, int delayMs = 0,
        bool autoReverse = false, bool repeatForever = false)
    {
        var animation = (DoubleAnimation)GetTemplate(new AnimationKey(durationMs, easing, autoReverse, repeatForever)).Clone();
        animation.From = from;
        animation.To = to;
        animation.BeginTime = TimeSpan.FromMilliseconds(delayMs);
        return animation;
    }

    internal static RectAnimation GetRectAnimation(Rect from, Rect to, int durationMs, int delayMs = 0)
    {
        var animation = (RectAnimation)GetRectTemplate(durationMs).Clone();
        animation.From = from;
        animation.To = to;
        animation.BeginTime = TimeSpan.FromMilliseconds(delayMs);
        return animation;
    }

    static DoubleAnimation GetTemplate(AnimationKey key)
    {
        if (AnimationCache.TryGetValue(key, out var cached)) return cached;
        var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(key.DurationMs))
        {
            EasingFunction = key.Easing switch
            {
                Ease.CubicIn => new CubicEase { EasingMode = EasingMode.EaseIn },
                Ease.CubicOut => new CubicEase { EasingMode = EasingMode.EaseOut },
                Ease.SineInOut => new SineEase { EasingMode = EasingMode.EaseInOut },
                _ => null
            },
            AutoReverse = key.AutoReverse,
            RepeatBehavior = key.RepeatForever ? RepeatBehavior.Forever : new RepeatBehavior(1)
        };
        animation.Freeze();
        AnimationCache.Add(key, animation);
        return animation;
    }

    static RectAnimation GetRectTemplate(int durationMs)
    {
        if (RectAnimationCache.TryGetValue(durationMs, out var cached)) return cached;
        var animation = new RectAnimation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        animation.Freeze();
        RectAnimationCache.Add(durationMs, animation);
        return animation;
    }

    static DoubleAnimationUsingKeyFrames GetToastTemplate(int holdMs)
    {
        if (ToastCache.TryGetValue(holdMs, out var cached)) return cached;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220 + holdMs))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220 + holdMs + 260))));
        fade.Freeze();
        ToastCache.Add(holdMs, fade);
        return fade;
    }

    /// 淡入＋由右滑入（頁面切換）。
    public static void FadeSlideIn(FrameworkElement el, double fromX = PageSlide, int ms = PageMs, int delayMs = 0)
    {
        if (!Enabled) { el.Opacity = 1; return; }
        if (delayMs > 0) el.Opacity = 0;                // 等待期間先藏起來，避免閃一下
        var tt = el.RenderTransform as TranslateTransform;
        if (tt is null || tt.IsFrozen) { tt = new TranslateTransform(); el.RenderTransform = tt; }
        el.BeginAnimation(UIElement.OpacityProperty, GetAnimation(0, 1, ms, Ease.CubicOut, delayMs));
        tt.BeginAnimation(TranslateTransform.XProperty, GetAnimation(fromX, 0, ms, Ease.CubicOut, delayMs));
    }

    /// 淡出後執行 done（例如把頁面設成 Collapsed）。
    public static void FadeOut(FrameworkElement el, Action done, int ms = PageOutMs)
    {
        if (!Enabled) { done(); return; }
        var a = GetAnimation(el.Opacity, 0, ms, Ease.CubicIn);
        a.Completed += (_, _) => { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = 1; done(); };
        el.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// 清單依序淡入：每一項延遲 StaggerMs（最多延遲 MaxStaggerMs）。
    public const int StaggerMs = 45, MaxStaggerMs = 360;
    public static void Stagger(System.Windows.Controls.Panel panel)
    {
        int i = 0;
        foreach (FrameworkElement child in panel.Children.OfType<FrameworkElement>())
            FadeSlideIn(child, 10, 220, Math.Min(i++ * StaggerMs, MaxStaggerMs));
    }

    /// 卡片進場：由下往上浮起＋淡入＋從 96% 放大，依序錯開。
    public const double CardRise = 14;
    public static void CardIn(FrameworkElement el, int index)
    {
        if (!Enabled) { el.Opacity = 1; return; }
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        var sc = new ScaleTransform(0.96, 0.96);
        var tt = new TranslateTransform(0, CardRise);
        el.RenderTransform = new TransformGroup { Children = { sc, tt } };
        el.Opacity = 0;
        var beginMs = Math.Min(index * 60, MaxStaggerMs);
        var fade = GetAnimation(0, 1, 300, Ease.CubicOut, beginMs);
        fade.Completed += (_, _) => { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = 1; el.RenderTransform = Transform.Identity; };
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty, GetAnimation(CardRise, 0, 300, Ease.CubicOut, beginMs));
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, GetAnimation(0.96, 1, 300, Ease.CubicOut, beginMs));
        sc.BeginAnimation(ScaleTransform.ScaleYProperty, GetAnimation(0.96, 1, 300, Ease.CubicOut, beginMs));
    }

    /// 空狀態提示上下緩慢浮動（無限循環）。
    public static void Float(FrameworkElement el, double amp = 5, double seconds = 2.2)
    {
        if (!Enabled) return;
        var tt = new TranslateTransform();
        el.RenderTransform = tt;
        tt.BeginAnimation(TranslateTransform.YProperty,
            GetAnimation(-amp, amp, (int)Math.Round(seconds * 1000), Ease.SineInOut, autoReverse: true, repeatForever: true));
    }

    /// 提示條：由下滑入、停留 holdMs、淡出後執行 done。重複呼叫會先取消上一次。
    public static void Toast(FrameworkElement el, int holdMs, Action done)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        var tt = el.RenderTransform as TranslateTransform;
        if (tt is null || tt.IsFrozen) { tt = new TranslateTransform(); el.RenderTransform = tt; }
        if (!Enabled) { el.Opacity = 1; return; }
        tt.BeginAnimation(TranslateTransform.YProperty, GetAnimation(18, 0, 220, Ease.CubicOut));
        var fade = (DoubleAnimationUsingKeyFrames)GetToastTemplate(holdMs).Clone();
        fade.Completed += (_, _) => done();
        el.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}

/// 進度條數值平滑：把 Value 綁到 local:SmoothProgress.Value，數值增加時 250ms 滑過去；變小（重設）時直接跳。
public static class SmoothProgress
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(double), typeof(SmoothProgress), new PropertyMetadata(0.0, OnChanged));
    public static double GetValue(DependencyObject d) => (double)d.GetValue(ValueProperty);
    public static void SetValue(DependencyObject d, double v) => d.SetValue(ValueProperty, v);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.RangeBase bar) return;
        double to = (double)e.NewValue, from = bar.Value;
        if (!SystemParameters.ClientAreaAnimation || to <= from)
        {
            bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
            bar.Value = to; return;
        }
        bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            Motion.GetAnimation(from, to, 250, Motion.Ease.CubicOut));
    }
}
