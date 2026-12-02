using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

public partial class DownloadStageControl : UserControl
{
    readonly IInstanceService _instances;
    readonly IModrinthService _modrinth;
    readonly CurseForgeService _curseForge;
    readonly ObservableCollection<ContentHit> _results = new();

    /// 在「遊戲」分頁建立了新實例（宿主可據此重新整理主畫面的實例清單）。
    public event Action? InstanceCreated;

    public DownloadStageControl(IInstanceService instances)
    {
        InitializeComponent();
        _instances = instances;
        _modrinth = new ModrinthService(instances);
        _curseForge = new CurseForgeService(instances);
        ResultsList.ItemsSource = _results;
        InitTasks();
        GamePanel.Initialize(instances);
        GamePanel.InstanceCreated += () => { InstanceCreated?.Invoke(); _ = LoadInstancesAsync(); };
        // 開頁就要把「分類／載入器／版本」下拉填好；以前只有換「類型」才會填，所以一開始拉下來是空的
        Loaded += async (_, _) => { await LoadInstancesAsync(); await RefreshFiltersAsync(); };
        InitDetail();
    }

    async Task LoadInstancesAsync()
    {
        var instances = await _instances.ListAsync();
        InstanceBox.ItemsSource = instances;
        InstanceBox.SelectedIndex = 0;
        TargetBox.ItemsSource = instances;
        TargetBox.SelectedItem = InstanceBox.SelectedItem;
    }

    /// 地圖：開啟地圖視窗（匯入 zip／資料夾／網址、CurseForge 地圖、備份、刪除），放進「安裝到實例」選的實例。
    void Maps_Click(object sender, RoutedEventArgs e)
    {
        if (InstanceBox.SelectedItem is not InstanceConfig inst)
        {
            _ = Dialogs.InfoAsync(Loc.T("Common.035"), Loc.T("DownloadStageControl.010"));
            return;
        }
        (Window.GetWindow(this) as MainWindow)?.ShowPage(Loc.T("Common.037"), Loc.T("Common.038"), new MapsPage(_instances, inst));
    }

    void Tab_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string;
        var tab = tag;
        GamePanel.Visibility = tab == "game" ? Visibility.Visible : Visibility.Collapsed;
        ContentPanel.Visibility = tab == "content" ? Visibility.Visible : Visibility.Collapsed;
        TasksPanel.Visibility = tab == "tasks" ? Visibility.Visible : Visibility.Collapsed;
        GameTab.Opacity = tab == "game" ? 1 : .55;
        ContentTab.Opacity = tab == "content" ? 1 : .55;
        TasksTab.Opacity = tab == "tasks" ? 1 : .55;
        if (tab == "tasks") RefreshTasks();
    }

    // ---------- 搜尋（分頁：上一頁／下一頁，一次顯示一頁） ----------
    const int PageSize = 20;
    /// 按下「搜尋」當下的條件；翻頁時沿用，不會被之後改動的篩選影響。
    record SearchState(string Source, string Text, ContentKind Kind, string? Mc, string? Loader, string? Category,
        string? Env, string Sort, LoaderType? CfLoader);
    SearchState? _search;
    int _pageIndex;        // 目前第幾頁（從 0 開始）
    int _totalPages;       // 總頁數；0＝不知道（CurseForge 沒給總數）
    bool _hasNext;
    bool _paging;

    async void Search_Click(object sender, RoutedEventArgs e)
    {
        _results.Clear(); _search = null; _pageIndex = 0; _totalPages = 0; _hasNext = false;
        UpdatePager();
        ContentStatus.Text = Loc.T("Common.024");
        try
        {
            _search = new SearchState(
                (SourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Modrinth",
                QueryBox.Text.Trim(), GetKind(),
                string.IsNullOrWhiteSpace(FilterMcBox.Text) ? null : FilterMcBox.Text.Trim(),
                (LoaderFilterBox.SelectedItem as FilterOption)?.Id,
                (CategoryBox.SelectedItem as FilterOption)?.Id,
                (EnvBox.SelectedItem as ComboBoxItem)?.Tag as string,
                (SortBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "relevance",
                (InstanceBox.SelectedItem as InstanceConfig)?.Loader);
        }
        catch (Exception ex) { ContentStatus.Text = Loc.T("Common.025") + ex.Message; return; }
        await GoToPageAsync(0);
    }

    async void Prev_Click(object sender, RoutedEventArgs e) => await GoToPageAsync(_pageIndex - 1);
    async void Next_Click(object sender, RoutedEventArgs e) => await GoToPageAsync(_pageIndex + 1);

    /// 載入指定的一頁，成功才換掉列表（失敗就停在原本那一頁）。
    async Task GoToPageAsync(int page)
    {
        if (_search is not { } s || _paging || page < 0) return;
        _paging = true; UpdatePager();
        try
        {
            int offset = page * PageSize;
            IReadOnlyList<ContentHit> hits;
            if (s.Source == "CurseForge")
            {
                hits = await _curseForge.SearchAsync(s.Text, s.Kind, s.Mc ?? "", s.CfLoader, offset: offset);
                if (hits.Count == 0 && page > 0) { _hasNext = false; ContentStatus.Text = Loc.T("DownloadStageControl.011", _results.Count); return; }
                _hasNext = hits.Count >= PageSize;   // CurseForge 沒給總數：這頁滿了就當作還有下一頁
                _totalPages = 0;
                ContentStatus.Text = Loc.T("DownloadStageControl.011", hits.Count);
            }
            else
            {
                var result = await _modrinth.SearchAsync(new ModrinthQuery(s.Text, s.Kind, s.Mc, s.Loader, s.Category, s.Env, s.Sort, offset, PageSize));
                hits = result.Hits;
                _totalPages = Math.Clamp((int)Math.Ceiling(result.Total / (double)PageSize), 1, 500);   // Modrinth 最多翻到第 10000 筆
                _hasNext = page + 1 < _totalPages;
                ContentStatus.Text = Loc.T("DownloadStageControl.012", result.Total, hits.Count);
            }
            _results.Clear();
            foreach (var hit in hits) _results.Add(hit);
            _pageIndex = page;
            if (_results.Count > 0) ResultsList.ScrollIntoView(_results[0]);
        }
        catch (Exception ex) { ContentStatus.Text = Loc.T("Common.025") + ex.Message; }
        finally { _paging = false; UpdatePager(); }
    }

    void UpdatePager()
    {
        Pager.Visibility = _search is not null && _results.Count > 0 && (_pageIndex > 0 || _hasNext) ? Visibility.Visible : Visibility.Collapsed;
        PrevBtn.IsEnabled = !_paging && _pageIndex > 0;
        NextBtn.IsEnabled = !_paging && _hasNext;
        PageText.Text = _totalPages > 0 ? Loc.T("DownloadStageControl.038", _pageIndex + 1, _totalPages) : Loc.T("DownloadStageControl.039", _pageIndex + 1);
    }

    async void InstallHit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ContentHit hit) return;
        ContentStatus.Text = Loc.T("DownloadStageControl.013", hit.Title);
        try
        {
            var source = (SourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Modrinth";
            if (source == "CurseForge")
            {
                var inst = InstanceBox.SelectedItem as InstanceConfig;
                if (hit.Kind == ContentKind.Modpack)
                    await _curseForge.InstallModpackAsync(hit.ProjectId);
                else
                {
                    if (inst is null) throw new InvalidOperationException(Loc.T("DownloadStageControl.014"));
                    await _curseForge.InstallFileAsync(inst.Id, hit.ProjectId, hit.Kind);
                }
            }
            else if (hit.Kind == ContentKind.Modpack)
            {
                await _modrinth.InstallModpackAsync(hit.ProjectId);
            }
            else
            {
                var inst = InstanceBox.SelectedItem as InstanceConfig;
                if (inst is null) throw new InvalidOperationException(Loc.T("DownloadStageControl.014"));
                await _modrinth.InstallAsync(inst.Id, hit.ProjectId, hit.Kind);
            }
            ContentStatus.Text = hit.Kind == ContentKind.Modpack ? Loc.T("Common.039", hit.Title) : Loc.T("Common.027", hit.Title);
        }
        catch (Exception ex) { ContentStatus.Text = Loc.T("Common.028") + ex.Message; }
    }

    async void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        await RefreshFiltersAsync();
    }

    void FiltersChanged(object sender, SelectionChangedEventArgs e) { }

    async Task RefreshFiltersAsync()
    {
        // 版本清單不靠網路，先填好（就算下面網路失敗，這個下拉也不會是空的）
        FilterMcBox.ItemsSource = new[] { "", "1.21.1", "1.21", "1.20.6", "1.20.4", "1.20.1", "1.19.4", "1.18.2", "1.16.5", "1.12.2", "1.8.9" };
        if (InstanceBox.SelectedItem is InstanceConfig inst0) FilterMcBox.Text = inst0.McVersion;
        try
        {
            var kind = GetKind();
            var categories = await _modrinth.GetCategoriesAsync(kind);
            CategoryBox.ItemsSource = new[] { new FilterOption("", Loc.T("DownloadStageControl.015")) }.Concat(categories).ToList();
            CategoryBox.DisplayMemberPath = "Name";
            CategoryBox.SelectedValuePath = "Id";
            CategoryBox.SelectedIndex = 0;

            var loaders = await _modrinth.GetLoadersAsync(kind);
            LoaderFilterBox.ItemsSource = new[] { new FilterOption("", Loc.T("DownloadStageControl.016")) }.Concat(loaders).ToList();
            LoaderFilterBox.DisplayMemberPath = "Name";
            LoaderFilterBox.SelectedValuePath = "Id";
            LoaderFilterBox.SelectedIndex = 0;

        }
        catch (Exception ex) { ContentStatus.Text = Loc.T("DownloadStageControl.017") + ex.Message; }
    }

    ContentKind GetKind() => ((KindBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "Shader" => ContentKind.Shader,
        "ResourcePack" => ContentKind.ResourcePack,
        "Modpack" => ContentKind.Modpack,
        _ => ContentKind.Mod
    };

    async void ImportLocal_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("DownloadStageControl.018"),
            Filter = Loc.T("Common.033")
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var cf = new CurseForgeService(_instances);
            var modrinth = new ModrinthService(_instances);
            if (dlg.FileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            {
                await modrinth.ImportMrpackAsync(dlg.FileName, System.IO.Path.GetFileNameWithoutExtension(dlg.FileName), default);
            }
            else
            {
                await cf.ImportLocalAsync(dlg.FileName);
            }
            _ = Dialogs.InfoAsync(Loc.T("DownloadStageControl.004"), Loc.T("DownloadStageControl.019"));
            await LoadInstancesAsync();
        }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("DownloadStageControl.004"), Loc.T("Common.029") + ex.Message); }
    }
}
