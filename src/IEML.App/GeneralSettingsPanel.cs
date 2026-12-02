using System.Windows;
using System.Windows.Controls;
using IEML.Core.Services;
namespace IEML.App;

/// 設置頁最上面的「語言／CurseForge 金鑰／更新」區塊。
/// （舊的 LauncherSettingsPage 有這些，但新版主畫面沒有任何按鈕會開它，所以搬到這裡。）
public sealed class GeneralSettingsPanel : StackPanel
{
    readonly ComboBox _lang = new() { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200, DisplayMemberPath = "Name", SelectedValuePath = "Code", Margin = new Thickness(0, 0, 0, 18) };
    readonly PasswordBox _key = new();
    readonly TextBlock _keyStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) };
    bool _filling;

    public GeneralSettingsPanel(MainViewModel vm)
    {
        Margin = new Thickness(0, 0, 0, 8);

        // ── 語言 ──
        if (Application.Current.TryFindResource("DarkComboBox") is Style cs) _lang.Style = cs;
        Children.Add(Head("語言 / Language"));
        FillLanguages();
        _lang.SelectionChanged += (_, _) => { if (!_filling && _lang.SelectedValue is string c) Loc.SetLanguage(c); };   // 即時生效
        Children.Add(_lang);

        // ── CurseForge API 金鑰 ──
        Children.Add(Head(Loc.T("LauncherSettingsPage.003")));
        Children.Add(Muted(Loc.T("LauncherSettingsPage.004"), new Thickness(0, 2, 0, 6)));
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var save = new Button { Content = Loc.T("Common.056"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(save, Dock.Right);
        save.Click += (_, _) => SaveKey();
        row.Children.Add(save);
        row.Children.Add(_key);
        Children.Add(row);
        _keyStatus.Text = CurseForgeSettings.SourceText;
        _keyStatus.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(_keyStatus);

        // ── 更新 ──
        var upd = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        upd.Children.Add(new Button { Content = Loc.T("Common.018"), Command = vm.CheckUpdateCommand, Padding = new Thickness(12, 5, 12, 5) });
        var auto = new CheckBox { Content = Loc.T("LauncherSettingsPage.013"), IsChecked = UpdateSettings.AutoCheck, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        auto.Click += (_, _) => UpdateSettings.AutoCheck = auto.IsChecked == true;
        upd.Children.Add(auto);
        Children.Add(upd);

        // 資源包可能新增語言：清單跟著更新
        Loaded += (_, _) => { ThemePackManager.Instance.Changed -= FillLanguages; ThemePackManager.Instance.Changed += FillLanguages; };
        Unloaded += (_, _) => ThemePackManager.Instance.Changed -= FillLanguages;
    }

    void FillLanguages()
    {
        _filling = true;
        try { _lang.ItemsSource = Loc.Languages; _lang.SelectedValue = Loc.Instance.Language; }
        finally { _filling = false; }
    }

    void SaveKey()
    {
        try
        {
            CurseForgeSettings.SetKey(_key.Password);
            _key.Clear();
            _keyStatus.Text = CurseForgeSettings.HasUserKey ? Loc.T("Common.030") : Loc.T("Common.031") + CurseForgeSettings.SourceText;
        }
        catch (Exception ex) { _keyStatus.Text = Loc.T("Common.032") + ex.Message; }
    }

    static TextBlock Head(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) };

    static TextBlock Muted(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }
}
