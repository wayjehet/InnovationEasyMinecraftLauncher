using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IEML.Core.Services;
namespace IEML.App;

/// 設置頁的「資源包」區塊（仿 Minecraft 的資源包畫面）：
///   「已啟用」可以同時放多個，排在上面的優先；「未啟用」放著備用。
///   卡片可以用滑鼠拖曳：在兩區之間拖＝啟用／停用，在「已啟用」裡拖＝調整順序；也可以按按鈕。
///   把 .zip 直接拖進這個區塊＝匯入。
public sealed class ThemePackEditor : StackPanel
{
    const string Fmt = "IEML.ThemePack";
    readonly Action<Dictionary<string, string>> _applyColors;
    readonly Func<Dictionary<string, string>> _currentColors;
    static ThemePackManager M => ThemePackManager.Instance;
    PackInfoDraft? _exportDraft;   // 非 null＝正在顯示「匯出資訊」表單
    string? _editingId;            // 非 null＝正在編輯這一包的資訊

    public ThemePackEditor(Action<Dictionary<string, string>> applyColors, Func<Dictionary<string, string>> currentColors)
    {
        _applyColors = applyColors; _currentColors = currentColors;
        AllowDrop = true;
        Background = Brushes.Transparent;            // 空白處也要接得到拖放
        Loaded += (_, _) => { M.Changed -= Rebuild; M.Changed += Rebuild; Rebuild(); };
        Unloaded += (_, _) => M.Changed -= Rebuild;
        Rebuild();
    }

    // ───────────── 小工具 ─────────────
    static TextBlock Txt(string text, double size, bool muted, bool bold = false, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };
        if (bold) t.FontWeight = FontWeights.SemiBold;
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "MutedBrush" : "TextBrush");
        return t;
    }

    static Button Btn(string text, Action click, bool small = false)
    {
        var b = new Button
        {
            Content = text, Margin = new Thickness(0, 0, 8, 6),
            Padding = small ? new Thickness(10, 3, 10, 3) : new Thickness(12, 5, 12, 5)
        };
        b.Click += (_, _) => click();
        return b;
    }

    static string? PackId(DragEventArgs e) => e.Data.GetDataPresent(Fmt) ? e.Data.GetData(Fmt) as string : null;

    /// 放到下一個訊息迴圈再改資料：拖放還在進行時不要重建畫面。
    void Defer(Action a) => Dispatcher.BeginInvoke(a);

    static bool OverButton(object? src, DependencyObject stop)
    {
        var d = src as DependencyObject;
        while (d is not null && !ReferenceEquals(d, stop))
        {
            if (d is ButtonBase) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    /// 拖曳時標出要放的位置：-1＝這張的上面、+1＝下面、0＝不標。
    static void Mark(Border box, int mode)
    {
        box.BorderThickness = mode < 0 ? new Thickness(1, 3, 1, 1) : mode > 0 ? new Thickness(1, 1, 1, 3) : new Thickness(1);
        box.SetResourceReference(Border.BorderBrushProperty, mode == 0 ? "LineBrush" : "AccentBrush");
    }

    static void Glow(Border zone, bool on) => zone.SetResourceReference(Border.BorderBrushProperty, on ? "AccentBrush" : "LineBrush");

    // ───────────── 畫面 ─────────────
    void Rebuild()
    {
        Children.Clear();
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        bar.Children.Add(Btn(Loc.T("ThemePack.002"), PickAndImport));
        bar.Children.Add(Btn(Loc.T("ThemePack.003"), () => { _exportDraft = ThemePackManager.LoadExportDraft(); _editingId = null; Rebuild(); }));
        bar.Children.Add(Btn(Loc.T("ThemePack.004"), OpenFolder));
        Children.Add(bar);
        Children.Add(Txt(Loc.T("ThemePack.005"), 11, true, margin: new Thickness(0, 0, 0, 4)));
        Children.Add(Txt(Loc.T("ThemePack.046"), 11, true, margin: new Thickness(0, 0, 0, 8)));

        if (_exportDraft is { } ed)
            Children.Add(InfoForm(Loc.T("ThemePack.051"), ed, null, Loc.T("ThemePack.062"), ExportWith, () => { _exportDraft = null; Rebuild(); }));

        var byId = M.Packs.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var enabled = M.Active.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        var disabled = M.Packs.Where(p => !M.Active.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).ToList();

        Children.Add(Zone(Loc.T("ThemePack.040", enabled.Count), true, enabled, Loc.T("ThemePack.042")));
        Children.Add(Zone(Loc.T("ThemePack.041", disabled.Count), false, disabled, Loc.T("ThemePack.043")));
    }

    UIElement Zone(string title, bool isEnabledZone, List<ThemePackInfo> packs, string emptyHint)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        outer.Children.Add(Txt(title, 13, false, bold: true, margin: new Thickness(0, 2, 0, 6)));

        var list = new StackPanel();
        var zone = new Border
        {
            Child = list, MinHeight = 56, Padding = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Background = Brushes.Transparent, AllowDrop = true
        };
        Glow(zone, false);

        if (packs.Count == 0)
            list.Children.Add(Txt(emptyHint, 12, true, margin: new Thickness(6, 14, 6, 14)));
        for (int i = 0; i < packs.Count; i++)
        {
            var pk = packs[i];
            if (pk.Id == _editingId)
                list.Children.Add(InfoForm(Loc.T("ThemePack.052", pk.Name), M.DraftOf(pk), pk.IconPath, Loc.T("ThemePack.063"),
                    d => SaveInfo(pk.Id, d), () => { _editingId = null; Rebuild(); }));
            else list.Children.Add(Row(pk, isEnabledZone, i));
        }

        // 拖到區塊的空白處：啟用區＝放到最後、未啟用區＝停用
        zone.DragOver += (_, e) =>
        {
            if (PackId(e) is null) return;
            e.Effects = DragDropEffects.Move; e.Handled = true; Glow(zone, true);
        };
        zone.DragLeave += (_, _) => Glow(zone, false);
        zone.Drop += (_, e) =>
        {
            Glow(zone, false);
            if (PackId(e) is not { } id) return;
            e.Handled = true;
            Defer(() => { if (isEnabledZone) M.Place(id, M.Active.Count); else M.SetActive(id, false); });
        };

        outer.Children.Add(zone);
        return outer;
    }

    UIElement Row(ThemePackInfo p, bool isEnabledZone, int index)
    {
        var box = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand
        };
        box.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        box.SetResourceReference(Border.BackgroundProperty, "PanelBg");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var grip = Txt("≡", 20, true, margin: new Thickness(0, 0, 10, 0));
        grip.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(grip);
        var icon = Icon(p);
        if (icon is not null) { icon.Margin = new Thickness(0, 0, 10, 0); Grid.SetColumn(icon, 1); grid.Children.Add(icon); }
        var body = new StackPanel();
        Grid.SetColumn(body, 2);
        grid.Children.Add(body);

        var title = (isEnabledZone ? $"{index + 1}. " : "") + p.Name + (p.Version.Length > 0 ? "  v" + p.Version : "");
        body.Children.Add(Txt(title, 13, false, bold: true, margin: new Thickness(0, 0, 0, 2)));
        if (p.Author.Length > 0) body.Children.Add(Txt(Loc.T("ThemePack.014", p.Author), 11, true));
        if (p.Description.Length > 0) body.Children.Add(Txt(p.Description, 12, true));
        body.Children.Add(Txt(Loc.T(p.Colors.Count > 0 ? "ThemePack.012" : "ThemePack.013", p.Textures.Count), 11, true, margin: new Thickness(0, 2, 0, p.AnimatedCount > 0 || p.LangFiles.Count > 0 ? 0 : 6)));
        if (p.AnimatedCount > 0) body.Children.Add(Txt(Loc.T("ThemePack.069", p.AnimatedCount), 11, true, margin: new Thickness(0, 0, 0, p.LangFiles.Count > 0 ? 0 : 6)));
        if (p.LangFiles.Count > 0) body.Children.Add(Txt(Loc.T("ThemePack.068", string.Join("、", p.LangFiles.Keys.OrderBy(x => x))), 11, true, margin: new Thickness(0, 0, 0, 6)));

        var row = new WrapPanel();
        if (isEnabledZone)
        {
            row.Children.Add(Btn("▲", () => M.Move(p.Id, -1), small: true));
            row.Children.Add(Btn("▼", () => M.Move(p.Id, +1), small: true));
            row.Children.Add(Btn(Loc.T("ThemePack.045"), () => M.SetActive(p.Id, false), small: true));
        }
        else row.Children.Add(Btn(Loc.T("ThemePack.044"), () => M.SetActive(p.Id, true), small: true));
        row.Children.Add(Btn(Loc.T("ThemePack.050"), () => { _editingId = p.Id; _exportDraft = null; Rebuild(); }, small: true));
        if (p.Colors.Count > 0) row.Children.Add(Btn(Loc.T("ThemePack.017"), () => _applyColors(new Dictionary<string, string>(p.Colors)), small: true));
        row.Children.Add(Btn(Loc.T("ThemePack.018"), () => Remove(p), small: true));
        body.Children.Add(row);
        box.Child = grid;

        // ── 拖曳來源：整張卡片都能拖（按到按鈕除外） ──
        Point? start = null;
        box.PreviewMouseLeftButtonDown += (_, e) => start = OverButton(e.OriginalSource, box) ? null : e.GetPosition(null);
        box.PreviewMouseLeftButtonUp += (_, _) => start = null;
        box.MouseMove += (_, e) =>
        {
            if (start is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - s.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - s.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            box.Opacity = 0.5;
            try { DragDrop.DoDragDrop(box, new DataObject(Fmt, p.Id), DragDropEffects.Move); }
            finally { box.Opacity = 1; }
        };

        // ── 拖曳目標（只有「已啟用」的卡片）：放在這張的上半＝它前面、下半＝它後面 ──
        if (isEnabledZone)
        {
            box.AllowDrop = true;
            box.DragOver += (_, e) =>
            {
                if (PackId(e) is null) return;
                e.Effects = DragDropEffects.Move; e.Handled = true;
                Mark(box, e.GetPosition(box).Y > box.ActualHeight / 2 ? 1 : -1);
            };
            box.DragLeave += (_, _) => Mark(box, 0);
            box.Drop += (_, e) =>
            {
                Mark(box, 0);
                if (PackId(e) is not { } id) return;
                e.Handled = true;
                int at = index + (e.GetPosition(box).Y > box.ActualHeight / 2 ? 1 : 0);
                Defer(() => M.Place(id, at));
            };
        }
        return box;
    }

    static Image? Icon(ThemePackInfo p)
    {
        if (p.IconPath is not { } path) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 96;
            bi.UriSource = new Uri(path);
            bi.EndInit(); bi.Freeze();
            return new Image { Source = bi, Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top, Stretch = Stretch.Uniform };
        }
        catch { return null; }
    }

    // ───────────── 拖進 .zip 匯入 ─────────────
    protected override void OnDragOver(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
        base.OnDragOver(e);
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            e.Handled = true;
            var copy = files.ToArray();
            Defer(() => ImportFiles(copy));          // 先讓檔案總管的拖放結束，再開始匯入
        }
        base.OnDrop(e);
    }

    void PickAndImport()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("ThemePack.002"), Filter = Loc.T("ThemePack.007"), Multiselect = true };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) ImportFiles(dlg.FileNames);
    }

    async void ImportFiles(IEnumerable<string> files)
    {
        var lines = new List<string>();
        ThemePackInfo? withColors = null;
        foreach (var f in files.Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            var r = M.Import(f);
            lines.Add(r.Ok ? r.Message : Path.GetFileName(f) + "：" + r.Message);
            if (r.Ok && r.Pack is { Colors.Count: > 0 } pack) withColors = pack;
        }
        if (lines.Count == 0) return;
        var msg = string.Join("\n", lines);
        if (withColors is not null)
        {
            if (await Dialogs.ConfirmAsync(Loc.T("ThemePack.002"), msg + "\n\n" + Loc.T("ThemePack.009", withColors.Name), Loc.T("ThemePack.010"), Loc.T("ThemePack.011")))
                _applyColors(new Dictionary<string, string>(withColors.Colors));
        }
        else await Dialogs.InfoAsync(Loc.T("ThemePack.002"), msg);
    }

    async void ExportWith(PackInfoDraft d)
    {
        if (d.Names.Values.All(string.IsNullOrWhiteSpace)) d.Names[""] = "MyTheme";
        var fileName = string.Concat(ThemePackManager.Pick(d.Names).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = Loc.T("ThemePack.003"), FileName = (fileName.Length > 0 ? fileName : "MyTheme") + ".zip", Filter = Loc.T("ThemePack.007") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            int n = M.Export(dlg.FileName, d, _currentColors());
            ThemePackManager.SaveExportDraft(d);
            _exportDraft = null; Rebuild();
            await Dialogs.InfoAsync(Loc.T("ThemePack.003"), Loc.T("ThemePack.020", n));
        }
        catch (Exception ex) { await Dialogs.InfoAsync(Loc.T("ThemePack.021"), ex.Message); }
    }

    async void SaveInfo(string id, PackInfoDraft d)
    {
        var was = _editingId;
        try { _editingId = null; M.UpdateInfo(id, d); Rebuild(); }
        catch (Exception ex) { _editingId = was; Rebuild(); await Dialogs.InfoAsync(Loc.T("ThemePack.021"), ex.Message); }
    }

    static BitmapImage? Thumb(string path, int px)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = px;
            bi.UriSource = new Uri(Path.GetFullPath(path));
            bi.EndInit(); bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    /// 圖示／標題／簡介／作者／版本 的編輯表單（編輯已匯入的包、匯出時共用）。標題與簡介可分語言填寫。
    UIElement InfoForm(string heading, PackInfoDraft src, string? existingIcon, string okText, Action<PackInfoDraft> ok, Action cancel)
    {
        var names = new Dictionary<string, string>(src.Names, StringComparer.OrdinalIgnoreCase);
        var descs = new Dictionary<string, string>(src.Descriptions, StringComparer.OrdinalIgnoreCase);
        string? iconSrc = src.IconPath;
        bool clearIcon = false;
        string cur = names.ContainsKey("") || descs.ContainsKey("") ? "" : Loc.Instance.Language;

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
        frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        var sp = new StackPanel();
        frame.Child = sp;
        sp.Children.Add(Txt(heading, 13, false, bold: true, margin: new Thickness(0, 0, 0, 8)));

        // ── 圖示 ──
        var iconHost = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0) };
        iconHost.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        void ShowIcon()
        {
            string? path = iconSrc ?? (clearIcon ? null : existingIcon);
            var img = path is null ? null : Thumb(path, 128);
            if (img is null)
            {
                var dash = Txt("—", 20, true);
                dash.HorizontalAlignment = HorizontalAlignment.Center; dash.VerticalAlignment = VerticalAlignment.Center;
                iconHost.Child = dash;
            }
            else iconHost.Child = new Image { Source = img, Stretch = Stretch.Uniform, Margin = new Thickness(2) };
        }
        ShowIcon();
        var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        iconRow.Children.Add(iconHost);
        var iconBtns = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        iconBtns.Children.Add(Btn(Loc.T("ThemePack.054"), () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("ThemePack.054"), Filter = Loc.T("ThemePack.065") };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) { iconSrc = dlg.FileName; clearIcon = false; ShowIcon(); }
        }, small: true));
        iconBtns.Children.Add(Btn(Loc.T("ThemePack.055"), () => { iconSrc = null; clearIcon = true; ShowIcon(); }, small: true));
        iconRow.Children.Add(iconBtns);
        sp.Children.Add(iconRow);

        TextBox Tb(bool multi)
        {
            var t = new TextBox { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8), MinHeight = 30 };
            if (multi) { t.AcceptsReturn = true; t.TextWrapping = TextWrapping.Wrap; t.MinHeight = 64; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            t.SetResourceReference(Control.BackgroundProperty, "WindowBg");
            t.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            t.SetResourceReference(Control.BorderBrushProperty, "LineBrush");
            t.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextBrush");
            return t;
        }
        var nameBox = Tb(false); var descBox = Tb(true); var authorBox = Tb(false); var verBox = Tb(false);
        authorBox.Text = src.Author; verBox.Text = src.Version;

        static void Put(Dictionary<string, string> m, string key, string text)
        {
            text = text.Trim();
            if (text.Length == 0) m.Remove(key); else m[key] = text;
        }
        void Fill() { nameBox.Text = names.TryGetValue(cur, out var n) ? n : ""; descBox.Text = descs.TryGetValue(cur, out var d) ? d : ""; }
        void Store() { Put(names, cur, nameBox.Text); Put(descs, cur, descBox.Text); }

        // ── 語言 ＋ 標題 ＋ 簡介 ──
        sp.Children.Add(Txt(Loc.T("ThemePack.056"), 11, true, margin: new Thickness(0, 0, 0, 3)));
        var combo = new ComboBox { MinHeight = 30, Margin = new Thickness(0, 0, 0, 4) };
        try { combo.Style = (Style)Application.Current.FindResource("DarkComboBox"); } catch { }
        combo.Items.Add(new ComboBoxItem { Content = Loc.T("ThemePack.057"), Tag = "" });
        foreach (var l in Loc.Languages) combo.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code });
        foreach (ComboBoxItem it in combo.Items) if ((string)it.Tag == cur) combo.SelectedItem = it;
        Fill();
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem it) return;
            Store(); cur = (string)it.Tag; Fill();
        };
        sp.Children.Add(combo);
        sp.Children.Add(Txt(Loc.T("ThemePack.067"), 11, true, margin: new Thickness(0, 0, 0, 8)));
        sp.Children.Add(Txt(Loc.T("ThemePack.058"), 11, true, margin: new Thickness(0, 0, 0, 3)));
        sp.Children.Add(nameBox);
        sp.Children.Add(Txt(Loc.T("ThemePack.059"), 11, true, margin: new Thickness(0, 0, 0, 3)));
        sp.Children.Add(descBox);
        sp.Children.Add(Txt(Loc.T("ThemePack.060"), 11, true, margin: new Thickness(0, 0, 0, 3)));
        sp.Children.Add(authorBox);
        sp.Children.Add(Txt(Loc.T("ThemePack.061"), 11, true, margin: new Thickness(0, 0, 0, 3)));
        sp.Children.Add(verBox);

        var btns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(Btn(okText, () =>
        {
            Store();
            ok(new PackInfoDraft
            {
                Names = names, Descriptions = descs, Author = authorBox.Text.Trim(), Version = verBox.Text.Trim(),
                IconPath = iconSrc, ClearIcon = clearIcon
            });
        }));
        btns.Children.Add(Btn(Loc.T("ThemePack.064"), cancel));
        sp.Children.Add(btns);
        return frame;
    }

    async void Remove(ThemePackInfo p)
    {
        if (!await Dialogs.ConfirmAsync(Loc.T("ThemePack.018"), Loc.T("ThemePack.019", p.Name), Loc.T("ThemePack.018"), Loc.T("Common.034"))) return;
        M.Remove(p.Id);
    }

    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(ThemePackManager.Root);
            Process.Start(new ProcessStartInfo(ThemePackManager.Root) { UseShellExecute = true });
        }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("ThemePack.021"), ex.Message); }
    }
}
