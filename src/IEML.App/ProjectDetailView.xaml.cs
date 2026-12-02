using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

/// 項目詳情頁：列出一個 Modrinth 專案的所有版本，選一個安裝（含前置模組）。
/// 下載頁與實例設置頁的內容分頁共用；覆蓋在搜尋結果上，「← 返回結果」觸發 BackRequested，由宿主負責切換顯示。
public partial class ProjectDetailView : UserControl
{
    /// 一個前置模組的一列：名稱＋版本下拉（預設「自動」＝自動挑最新相容版；展開時才載入該專案的版本清單）。
    sealed class DepChoice
    {
        public string? Id { get; init; }          // null＝自動
        public string Text { get; init; } = "";
        public override string ToString() => Text;
    }

    sealed class DepRow : INotifyPropertyChanged
    {
        public string ProjectId { get; init; } = "";
        public string Title { get; init; } = "";
        public bool Required { get; init; }
        public bool VersionsLoaded { get; set; }
        public static readonly DepChoice Auto = new() { Id = null, Text = Loc.T("ProjectDetailView.007") };
        public ObservableCollection<DepChoice> Choices { get; } = new() { Auto };
        public DepChoice Choice { get; set; } = Auto;
        bool _sel;
        public bool Selected { get => _sel; set { _sel = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); } }
        public string Label => (Required ? Loc.T("ProjectDetailView.008") : Loc.T("ProjectDetailView.009")) + Title;
        public Visibility RequiredVisibility => Required ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OptionalVisibility => Required ? Visibility.Collapsed : Visibility.Visible;
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    IVersionSource? _src;
    ContentHit? _hit;
    InstanceConfig? _target;
    int _load;
    readonly Dictionary<string, string> _depTitles = new();

    public event Action? BackRequested;
    /// 成功安裝（或建立整合包實例）後觸發。
    public event Action? Installed;

    public ProjectDetailView()
    {
        InitializeComponent();
        VersionList.PreviewMouseWheel += ForwardWheelToOuterScrollViewer;
    }

    static void ForwardWheelToOuterScrollViewer(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject source) return;
        var parent = VisualTreeHelper.GetParent(source);
        while (parent is not null && parent is not ScrollViewer)
            parent = VisualTreeHelper.GetParent(parent);
        if (parent is not ScrollViewer scrollViewer) return;

        e.Handled = true;
        scrollViewer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    /// src＝版本來源（Modrinth 或 CurseForge）；target＝要安裝到的實例，整合包不需要（會建立新實例），可傳 null。
    public async Task ShowAsync(IVersionSource src, ContentHit hit, InstanceConfig? target)
    {
        _src = src; _hit = hit; _target = target;
        var isPack = hit.Kind == ContentKind.Modpack;
        TitleText.Text = hit.Title;
        DescText.Text = hit.Description;
        SetIcon(hit.IconUrl);
        LongDescText.Text = ""; LongDescScroll.Visibility = Visibility.Collapsed; DescToggle.Visibility = Visibility.Collapsed; DescToggle.Content = Loc.T("ProjectDetailView.002");
        MatchOnly.Visibility = AutoDeps.Visibility = isPack ? Visibility.Collapsed : Visibility.Visible;
        TargetText.Text = isPack ? Loc.T("ProjectDetailView.010")
            : target is null ? Loc.T("ProjectDetailView.011")
            : Loc.T("ProjectDetailView.012", target.Name, target.McVersion, target.Loader);
        VersionList.ItemsSource = null;
        ClearDeps();
        InstallButton.IsEnabled = false;
        StatusText.Text = Loc.T("ProjectDetailView.013");
        _ = LoadLongDescAsync(hit);
        await LoadVersionsAsync();
    }

    void SetIcon(string? url)
    {
        IconLoader.SetUrl(IconImage, null); IconImage.Source = null; IconBorder.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return;
        IconBorder.Visibility = Visibility.Visible;
        IconLoader.SetUrl(IconImage, url);   // 背景載入；WebP 也能顯示
    }

    async Task LoadLongDescAsync(ContentHit hit)
    {
        if (_src is null) return;
        try
        {
            var text = await _src.GetLongDescriptionAsync(hit);
            if (!ReferenceEquals(_hit, hit) || string.IsNullOrWhiteSpace(text)) return;   // 期間已換別的專案、或沒有說明
            LongDescText.Text = text;
            DescToggle.Visibility = Visibility.Visible;
        }
        catch { /* 取不到長說明不影響安裝 */ }
    }

    void DescToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = LongDescScroll.Visibility != Visibility.Visible;
        LongDescScroll.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DescToggle.Content = show ? Loc.T("ProjectDetailView.014") : Loc.T("ProjectDetailView.002");
    }

    async Task LoadVersionsAsync()
    {
        if (_hit is not { } hit || _src is null) return;
        var token = ++_load;
        try
        {
            var filtering = MatchOnly.IsChecked == true && hit.Kind != ContentKind.Modpack && _target is not null;
            var list = (await _src.ListVersionsAsync(hit, _target, filtering)).ToList();
            if (token != _load) return; // 期間又換了項目或篩選
            VersionList.ItemsSource = list;
            StatusText.Text = list.Count == 0
                ? (filtering ? Loc.T("ProjectDetailView.015") : Loc.T("ProjectDetailView.016"))
                : Loc.T("ProjectDetailView.017", list.Count);
            if (list.Count > 0) VersionList.SelectedIndex = 0;
        }
        catch (Exception ex) { if (token == _load) StatusText.Text = Loc.T("ProjectDetailView.018") + ex.Message; }
    }

    async void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _hit is null) return;
        await LoadVersionsAsync();
    }

    void ClearDeps()
    {
        RequiredText.Text = "";
        ChangelogText.Text = "";
        DepList.ItemsSource = null;
    }

    string DepTitle(string id) => _depTitles.TryGetValue(id, out var t) && t != "" ? t : id;

    async void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ClearDeps();
        InstallButton.IsEnabled = false;
        if (VersionList.SelectedItem is not ContentVersion v || _src is null) { InstallButton.IsEnabled = false; return; }
        var log = (v.Changelog ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        ChangelogText.Text = log.Length == 0 ? "" : Loc.T("ProjectDetailView.019") + (log.Length > 160 ? log[..160] + "…" : log);

        var req = v.Deps.Where(d => d.Kind == "required" && d.ProjectId != null).Select(d => d.ProjectId!).Distinct().ToList();
        var opt = v.Deps.Where(d => d.Kind == "optional" && d.ProjectId != null).Select(d => d.ProjectId!).Distinct().ToList();
        var need = req.Concat(opt).Where(id => !_depTitles.ContainsKey(id)).ToList();
        if (need.Count > 0)
        {
            try { foreach (var kv in await _src.GetProjectTitlesAsync(need)) _depTitles[kv.Key] = kv.Value; }
            catch { /* 查不到名稱就顯示 id，不影響安裝 */ }
        }
        if (VersionList.SelectedItem != v) return; // 等待期間使用者又選了別的版本
        RequiredText.Text = req.Count == 0 && opt.Count == 0 ? Loc.T("ProjectDetailView.020") : Loc.T("ProjectDetailView.021");
        DepList.ItemsSource = req.Select(id => new DepRow { ProjectId = id, Title = DepTitle(id), Required = true, Selected = true })
            .Concat(opt.Select(id => new DepRow { ProjectId = id, Title = DepTitle(id), Required = false }))
            .ToList();
        InstallButton.IsEnabled = true;
    }

    // 展開某個前置模組的版本下拉時才去查它的版本（避免一開頁就對每個前置發一次請求）
    async void DepCombo_DropDownOpened(object? sender, EventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DepRow row } || row.VersionsLoaded || _src is null) return;
        row.VersionsLoaded = true;
        try
        {
            var list = await _src.ListVersionsAsync(new ContentHit(row.ProjectId, row.Title, "", null, ContentKind.Mod), _target, _target is not null);
            foreach (var v in list)
                row.Choices.Add(new DepChoice { Id = v.Id, Text = $"{v.Number}（{v.TypeText} · {v.Date:yyyy-MM-dd}）" });
            if (list.Count == 0) row.Choices.Add(new DepChoice { Id = null, Text = Loc.T("ProjectDetailView.022") });
        }
        catch (Exception ex) { row.VersionsLoaded = false; StatusText.Text = Loc.T("ProjectDetailView.023", row.Title, ex.Message); }
    }

    // 為可選前置指定了版本 → 自動勾選它（否則指定了也不會安裝）
    void DepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepRow row } && !row.Required && row.Choice?.Id is not null) row.Selected = true;
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_hit is not { } hit || VersionList.SelectedItem is not ContentVersion v || _src is null) return;
        if (hit.Kind != ContentKind.Modpack && _target is null) { StatusText.Text = Loc.T("ProjectDetailView.024"); return; }
        InstallButton.IsEnabled = false;
        StatusText.Text = Loc.T("ProjectDetailView.025", hit.Title, v.Number);
        try
        {
            var rows = (DepList.ItemsSource as IEnumerable<DepRow>)?.ToList() ?? new List<DepRow>();
            var optional = rows.Where(r => !r.Required && r.Selected).Select(r => r.ProjectId).ToList();
            var pinned = rows.Where(r => r.Choice?.Id is not null).ToDictionary(r => r.ProjectId, r => r.Choice!.Id!);
            var warnings = await _src.InstallVersionAsync(_target, hit, v, AutoDeps.IsChecked == true, optional, default, pinned);
            StatusText.Text = (hit.Kind == ContentKind.Modpack ? Loc.T("Common.039", hit.Title) : Loc.T("ProjectDetailView.026", hit.Title, v.Number))
                              + (warnings.Count > 0 ? "\n" + string.Join("\n", warnings) : "");
            Installed?.Invoke();
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.028") + ex.Message; }
        finally { InstallButton.IsEnabled = true; }
    }

    void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
}
