using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IEML.Core.Services;
using Microsoft.Win32;
namespace IEML.App;

/// 設置頁的「自訂圖片」編輯區：每個部位一列（縮圖、狀態、選圖、清除），支援九宮格／像素風設定，
/// 以及素材包（zip）匯出／匯入。變更立刻套用到所有畫面。
public sealed class SkinEditor : StackPanel
{
    public SkinEditor()
    {
        Loaded += (_, _) =>
        {
            SkinManager.Instance.Changed -= Rebuild;
            SkinManager.Instance.Changed += Rebuild;
            Rebuild();
        };
        Unloaded += (_, _) => SkinManager.Instance.Changed -= Rebuild;
    }

    string? _selectedKey;

    static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    Button MakeButton(string text, Action click)
    {
        var b = new Button
        {
            Content = text, Height = 32, Margin = new Thickness(0, 0, 8, 6),
            Style = (Style)Application.Current.FindResource("GhostButton")
        };
        b.Click += (_, _) => click();
        return b;
    }

    TextBlock Hint(string text, double size = 11, Thickness? margin = null) => new()
    {
        Text = text, Foreground = Res("MutedBrush"), FontSize = size, TextWrapping = TextWrapping.Wrap,
        Margin = margin ?? new Thickness(0, 0, 0, 6)
    };

    void Rebuild()
    {
        Children.Clear();
        var sm = SkinManager.Instance;

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        bar.Children.Add(MakeButton(Loc.T("SkinEditor.001"), OpenFolder));
        bar.Children.Add(MakeButton(Loc.T("SkinEditor.002"), ExportPack));
        bar.Children.Add(MakeButton(Loc.T("SkinEditor.003"), ImportPack));
        bar.Children.Add(MakeButton(Loc.T("SkinEditor.004"), ClearAll));
        Children.Add(bar);
        Children.Add(Hint(Loc.T("SkinEditor.005") +
                          Loc.T("SkinEditor.006") +
                          Loc.T("SkinEditor.007")));

        // 下拉選單：選一個部位，只顯示那個部位的設定（取代原本把所有部位一次列出的長清單）
        var slots = SkinManager.Slots.ToList();
        if (_selectedKey is null || !slots.Any(x => x.Key == _selectedKey)) _selectedKey = slots.FirstOrDefault()?.Key;

        Children.Add(new TextBlock { Text = Loc.T("SkinEditor.008"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 4) });
        var combo = new ComboBox { Margin = new Thickness(0, 0, 0, 8), MinHeight = 30 };
        try { combo.Style = (Style)Application.Current.FindResource("DarkComboBox"); } catch { }
        int selIndex = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            var sl = slots[i];
            bool has = sm.Get(sl.Key) is not null;
            combo.Items.Add(new ComboBoxItem { Content = $"{(has ? "● " : "○ ")}{sl.Group} ▸ {sl.Title}", Tag = sl.Key });
            if (sl.Key == _selectedKey) selIndex = i;
        }
        combo.SelectedIndex = selIndex;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem it && it.Tag is string k && k != _selectedKey) { _selectedKey = k; Rebuild(); }
        };
        Children.Add(combo);
        Children.Add(Hint(Loc.T("SkinEditor.009")));

        var slot = slots.FirstOrDefault(x => x.Key == _selectedKey);
        if (slot is null) return;
        Children.Add(Row(slot.Key, slot.Title, slot.Hint, false));
        if (sm.Get(slot.Key) is not null && slot.Key != "logo") Children.Add(OptionsRow(slot));
        if (slot.States)
            foreach (var (suffix, title) in SkinManager.StateInfo)
                Children.Add(Row(slot.Key + suffix, "└ " + title, "", true));
    }

    UIElement Row(string key, string title, string hint, bool indent)
    {
        var sm = SkinManager.Instance;
        var g = new Grid { Margin = new Thickness(indent ? 24 : 0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumb = new Border
        {
            Width = 48, Height = 30, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Background = Res("WindowBg"), BorderBrush = Res("LineBrush"), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Image { Source = sm.Get(key), Stretch = Stretch.Uniform, Margin = new Thickness(2) }
        };
        g.Children.Add(thumb);

        bool user = sm.HasUserFile(key), any = sm.Get(key) is not null;
        string status = user ? Loc.T("SkinEditor.010") : any ? Loc.T("SkinEditor.011") : Loc.T("SkinEditor.012");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = status + (string.IsNullOrEmpty(hint) ? "" : "　" + hint) + "　" + key + ".png",
            Foreground = Res("MutedBrush"), FontSize = 10.5, TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        btns.Children.Add(MakeSmall(Loc.T("SkinEditor.013"), () => Pick(key)));
        if (user) btns.Children.Add(MakeSmall(Loc.T("Common.057"), () => Clear(key)));
        Grid.SetColumn(btns, 2);
        g.Children.Add(btns);
        return g;
    }

    Button MakeSmall(string text, Action click)
    {
        var b = MakeButton(text, click);
        b.Height = 28; b.Margin = new Thickness(6, 0, 0, 0);
        return b;
    }

    UIElement OptionsRow(SkinSlot slot)
    {
        var sm = SkinManager.Instance;
        var o = sm.Options(slot.Key);
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(54, 0, 0, 4) };
        p.Children.Add(new TextBlock { Text = Loc.T("SkinEditor.014"), Foreground = Res("MutedBrush"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var tb = new TextBox { Width = 46, Text = o.Slice.ToString(), IsEnabled = slot.Key != "background" };
        var cb = new CheckBox { Content = Loc.T("SkinEditor.015"), IsChecked = o.Pixel, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
        p.Children.Add(tb);
        p.Children.Add(new TextBlock { Text = "px", Foreground = Res("MutedBrush"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        p.Children.Add(cb);

        void Apply()
        {
            int n = int.TryParse(tb.Text, out var v) ? Math.Clamp(v, 0, 2048) : 0;
            if (n == o.Slice && (cb.IsChecked == true) == o.Pixel) return;
            try { sm.SetOptions(slot.Key, n, cb.IsChecked == true); }
            catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("SkinEditor.016"), ex.Message); }
        }
        tb.LostFocus += (_, _) => Apply();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        cb.Click += (_, _) => Apply();
        return p;
    }

    // ---------- 動作 ----------
    void Pick(string key)
    {
        var dlg = new OpenFileDialog { Title = Loc.T("SkinEditor.017"), Filter = Loc.T("SkinEditor.018") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try { SkinManager.Instance.Import(key, dlg.FileName); }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("SkinEditor.019"), ex.Message); }
    }

    void Clear(string key)
    {
        try { SkinManager.Instance.Clear(key); }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("SkinEditor.020"), ex.Message); }
    }

    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(ArtAssets.UserDir);
            Process.Start(new ProcessStartInfo(ArtAssets.UserDir) { UseShellExecute = true });
        }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("SkinEditor.021"), ex.Message); }
    }

    async void ExportPack()
    {
        var dlg = new SaveFileDialog { Title = Loc.T("SkinEditor.002"), FileName = "IEML-skin.zip", Filter = Loc.T("SkinEditor.022") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            int n = SkinManager.Instance.ExportPack(dlg.FileName);
            if (n == 0) { try { File.Delete(dlg.FileName); } catch { } await Dialogs.InfoAsync(Loc.T("SkinEditor.002"), Loc.T("SkinEditor.023")); }
            else await Dialogs.InfoAsync(Loc.T("SkinEditor.002"), Loc.T("SkinEditor.024", n));
        }
        catch (Exception ex) { await Dialogs.InfoAsync(Loc.T("SkinEditor.025"), ex.Message); }
    }

    async void ImportPack()
    {
        var dlg = new OpenFileDialog { Title = Loc.T("SkinEditor.003"), Filter = Loc.T("SkinEditor.022") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("SkinEditor.003"), Loc.T("SkinEditor.026"), Loc.T("Common.081"), Loc.T("Common.034"))) return;
        try
        {
            int n = SkinManager.Instance.ImportPack(dlg.FileName);
            await Dialogs.InfoAsync(Loc.T("SkinEditor.003"), n == 0 ? Loc.T("SkinEditor.027") : Loc.T("SkinEditor.028", n));
        }
        catch (Exception ex) { await Dialogs.InfoAsync(Loc.T("SkinEditor.029"), ex.Message); }
    }

    async void ClearAll()
    {
        if (!await Dialogs.ConfirmAsync(Loc.T("SkinEditor.004"), Loc.T("SkinEditor.030"), Loc.T("SkinEditor.004"), Loc.T("Common.034"))) return;
        try { SkinManager.Instance.ClearAll(); }
        catch (Exception ex) { await Dialogs.InfoAsync(Loc.T("SkinEditor.020"), ex.Message); }
    }
}
