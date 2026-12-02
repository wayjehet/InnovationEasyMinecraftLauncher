using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Services;
namespace IEML.App;

/// 崩潰原因分析頁：讀崩潰報告、hs_err、latest.log 與遊戲輸出，列出最可能的原因與處理方式。
public sealed class CrashPage : UserControl
{
    readonly string _gameDir;
    readonly DateTime? _since;
    readonly StackPanel _body = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    CrashAnalysis? _result;

    public CrashPage(string gameDir, DateTime? since = null)
    {
        _gameDir = gameDir;
        _since = since;
        SetResourceReference(ForegroundProperty, "TextBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(Btn(Loc.T("CrashAnalysis.003"), () => _ = RunAsync()));
        bar.Children.Add(Btn(Loc.T("CrashAnalysis.004"), Copy));
        bar.Children.Add(Btn(Loc.T("CrashAnalysis.005"), OpenFolder));
        bar.Children.Add(_status);

        var dock = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body });
        Content = dock;
        Loaded += (_, _) => _ = RunAsync();
    }

    static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    async Task RunAsync()
    {
        _status.Text = "…";
        try
        {
            var dir = _gameDir; var since = _since;
            _result = await Task.Run(() => CrashAnalyzer.Analyze(dir, since));
            Render(_result);
            _status.Text = "";
        }
        catch (Exception ex) { _status.Text = Loc.T("Common.059") + ex.Message; }
    }

    void Render(CrashAnalysis a)
    {
        _body.Children.Clear();
        if (a.Sources.Count == 0)
        {
            _body.Children.Add(Text(Loc.T("CrashAnalysis.007"), muted: true));
            return;
        }
        _body.Children.Add(Text(Loc.T("CrashAnalysis.006", string.Join("、", a.Sources)), muted: true, margin: new Thickness(0, 0, 0, 10)));
        foreach (var f in a.Findings) _body.Children.Add(Card(f));
        if (a.KeyLines.Length > 0)
        {
            _body.Children.Add(Text(Loc.T("CrashAnalysis.100"), bold: true, margin: new Thickness(0, 8, 0, 4)));
            var box = new TextBox
            {
                Text = a.KeyLines, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas, Microsoft JhengHei UI"),
                FontSize = 12, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            _body.Children.Add(box);
        }
    }

    static Border Card(CrashFinding f)
    {
        var inner = new StackPanel();
        inner.Children.Add(Text(f.Title, bold: true, size: 14));
        inner.Children.Add(Text(f.Detail, margin: new Thickness(0, 6, 0, 0)));
        var card = new Border { Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = inner };
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        card.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        return card;
    }

    static TextBlock Text(string text, bool bold = false, bool muted = false, double size = 13, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = margin ?? new Thickness(0) };
        if (bold) t.FontWeight = FontWeights.Bold;
        if (muted) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    void Copy()
    {
        if (_result is null) return;
        var sb = new StringBuilder();
        sb.AppendLine("IEML " + AppInfo.Version);
        sb.AppendLine(Loc.T("CrashAnalysis.006", string.Join(", ", _result.Sources)));
        foreach (var f in _result.Findings) { sb.AppendLine(); sb.AppendLine("## " + f.Title); sb.AppendLine(f.Detail); }
        if (_result.KeyLines.Length > 0) { sb.AppendLine(); sb.AppendLine(_result.KeyLines); }
        try { Clipboard.SetText(sb.ToString()); _status.Text = Loc.T("Common.058"); }
        catch (Exception ex) { _status.Text = Loc.T("Common.059") + ex.Message; }
    }

    void OpenFolder()
    {
        try
        {
            var crash = Path.Combine(_gameDir, "crash-reports");
            var dir = Directory.Exists(crash) ? crash : _gameDir;
            if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
}
