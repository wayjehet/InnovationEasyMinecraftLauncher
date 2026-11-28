using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IEML.Core.Contracts;
using IEML.Core.Services;
namespace IEML.App;

public partial class PublicServerPage : UserControl
{
    readonly PublicServerService _svc = new();
    readonly ServerPingService _ping = new();
    readonly List<PublicServer> _items = new();
    readonly Dictionary<string, ServerStatus> _live = new(StringComparer.OrdinalIgnoreCase);
    string _keyword = "";
    int _page = 1;

    public ObservableCollection<string> Lines { get; } = new();

    public PublicServerPage()
    {
        InitializeComponent(); DataContext = this;
        Loaded += async (_, _) => await LoadAsync();
    }

    static string Fmt(PublicServer s, ServerStatus? live)
    {
        var line = $"{s.Name}  —  {s.Address}";
        if (s.Version is not null) line += $"  [{s.Version}]";
        if (live is not null)
            line += live.Online ? Loc.T("PublicServerPage.008", live.Players, live.MaxPlayers, live.LatencyMs) : Loc.T("PublicServerPage.009");
        else if (s.Players is not null)
            line += Loc.T("PublicServerPage.010", s.Players, (s.MaxPlayers is null ? "" : "/" + s.MaxPlayers));
        return line;
    }

    void Rebuild()
    {
        var sel = List.SelectedIndex;
        Lines.Clear();
        foreach (var s in _items) Lines.Add(Fmt(s, _live.GetValueOrDefault(s.Address)));
        if (sel >= 0 && sel < Lines.Count) List.SelectedIndex = sel;
    }

    async Task LoadAsync()
    {
        SearchBtn.IsEnabled = PrevBtn.IsEnabled = NextBtn.IsEnabled = false;
        StatusText.Text = Loc.T("Common.054");
        try
        {
            var r = await _svc.SearchAsync(_keyword, _page);
            _items.Clear(); _items.AddRange(r); _live.Clear();
            Rebuild();
            PageText.Text = _svc.LastTotalPages > 0 ? Loc.T("PublicServerPage.011", _page, Math.Min(_svc.LastTotalPages, 100)) : Loc.T("PublicServerPage.012", _page);
            StatusText.Text = r.Count == 0 ? Loc.T("PublicServerPage.013") : Loc.T("PublicServerPage.014", r.Count) + (_svc.LastTotal > 0 ? Loc.T("PublicServerPage.015", _svc.LastTotal) : "") + Loc.T("PublicServerPage.016");
            NextBtn.IsEnabled = _svc.LastTotalPages > 0 ? _page < Math.Min(_svc.LastTotalPages, 100) : r.Count >= 25 && _page < 100;
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.071") + ex.Message; }
        finally { SearchBtn.IsEnabled = true; PrevBtn.IsEnabled = _page > 1; }
    }

    async void Search_Click(object s, RoutedEventArgs e) { _keyword = KeywordBox.Text; _page = 1; await LoadAsync(); }
    void KeywordBox_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.Enter) Search_Click(s, e); }
    async void Prev_Click(object s, RoutedEventArgs e) { if (_page > 1) { _page--; await LoadAsync(); } }
    async void Next_Click(object s, RoutedEventArgs e) { _page++; await LoadAsync(); }

    PublicServer? Selected => List.SelectedIndex >= 0 && List.SelectedIndex < _items.Count ? _items[List.SelectedIndex] : null;

    async void Live_Click(object s, RoutedEventArgs e)
    {
        var sv = Selected;
        if (sv is null) { StatusText.Text = Loc.T("PublicServerPage.017"); return; }
        StatusText.Text = Loc.T("PublicServerPage.018", sv.Address);
        try { _live[sv.Address] = await _ping.PingAsync(sv.Address); Rebuild(); StatusText.Text = Loc.T("PublicServerPage.019"); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.071") + ex.Message; }
    }

    async void Fav_Click(object s, RoutedEventArgs e)
    {
        var sv = Selected;
        if (sv is null) { StatusText.Text = Loc.T("PublicServerPage.017"); return; }
        try { await _ping.SaveFavoriteAsync(sv.Address); StatusText.Text = Loc.T("PublicServerPage.020", sv.Address); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.071") + ex.Message; }
    }

    void Copy_Click(object s, RoutedEventArgs e)
    {
        var sv = Selected;
        if (sv is null) { StatusText.Text = Loc.T("PublicServerPage.017"); return; }
        try { Clipboard.SetText(sv.Address); StatusText.Text = Loc.T("PublicServerPage.021"); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.059") + ex.Message; }
    }
}
