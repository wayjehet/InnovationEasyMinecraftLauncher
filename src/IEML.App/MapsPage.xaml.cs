using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

public partial class MapsPage : UserControl
{
    readonly MapService _maps;
    readonly CurseForgeService _cf;
    readonly InstanceConfig _inst;
    bool _busy;
    int _offset;
    public ObservableCollection<WorldInfo> Worlds { get; } = new();
    public ObservableCollection<MapHit> Hits { get; } = new();

    public MapsPage(IInstanceService instances, InstanceConfig inst)
    {
        _maps = new MapService(instances);
        _cf = new CurseForgeService(instances);
        _inst = inst;
        InitializeComponent();
        DataContext = this;
        Info.Text = Loc.T("MapsPage.012", inst.Name, inst.McVersion);
        McBox.Text = inst.McVersion;
        CfNote.Text = CurseForgeSettings.HasKey
            ? Loc.T("MapsPage.013")
            : Loc.T("MapsPage.014");
        Reload();
    }

    void Reload()
    {
        Worlds.Clear();
        foreach (var w in _maps.List(_inst.Id)) Worlds.Add(w);
        StatusText.Text = Worlds.Count == 0 ? Loc.T("MapsPage.015") : Loc.T("MapsPage.016", Worlds.Count);
    }

    async Task RunAsync(string title, Func<IProgress<(string Stage, double Percent)>, Task<string>> work)
    {
        if (_busy) { StatusText.Text = Loc.T("MapsPage.017"); return; }
        _busy = true;
        Bar.Value = 0;
        Bar.Visibility = Visibility.Visible;
        try
        {
            var prog = new Progress<(string Stage, double Percent)>(p =>
            {
                StatusText.Text = $"{title}：{p.Stage}";
                Bar.Value = Math.Clamp(p.Percent, 0, 100);
            });
            var msg = await work(prog);
            Reload();
            StatusText.Text = msg;
        }
        catch (Exception ex) { StatusText.Text = Loc.T("MapsPage.018", title, ex.Message); }
        finally { _busy = false; Bar.Visibility = Visibility.Collapsed; }
    }

    async void ImportZip_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("MapsPage.019"), Filter = Loc.T("MapsPage.020") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(Loc.T("Common.081"), async p => Loc.T("MapsPage.021", await _maps.ImportZipAsync(_inst.Id, dlg.FileName, null, p)));
    }

    async void ImportFolder_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("MapsPage.022") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(Loc.T("Common.081"), async p => Loc.T("MapsPage.021", await _maps.ImportFolderAsync(_inst.Id, dlg.FolderName, p)));
    }

    async void Url_Click(object s, RoutedEventArgs e)
    {
        var url = UrlBox.Text.Trim();
        if (url.Length == 0) { StatusText.Text = Loc.T("MapsPage.023"); return; }
        await RunAsync(Loc.T("Common.074"), async p => Loc.T("MapsPage.021", await _maps.DownloadAndImportAsync(_inst.Id, url, p)));
        UrlBox.Clear();
    }

    async void Backup_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not WorldInfo w) return;
        await RunAsync(Loc.T("MapsPage.008"), async p =>
        {
            p.Report((Loc.T("MapsPage.024", w.Name), 50));
            return Loc.T("MapsPage.025", await _maps.BackupAsync(_inst.Id, w));
        });
    }

    async void Delete_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not WorldInfo w) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("MapsPage.026"), Loc.T("MapsPage.027", w.Name), Loc.T("MapsPage.028"))) return;
        try { _maps.Delete(w); Reload(); StatusText.Text = Loc.T("MapsPage.029", w.Name); }
        catch (Exception ex) { StatusText.Text = Loc.T("MapsPage.030") + ex.Message; }
    }

    void OpenFolder_Click(object s, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_maps.SavesDir(_inst.Id));
        Process.Start(new ProcessStartInfo(_maps.SavesDir(_inst.Id)) { UseShellExecute = true });
    }

    void Refresh_Click(object s, RoutedEventArgs e) => Reload();

    async void Search_Click(object s, RoutedEventArgs e) { Hits.Clear(); _offset = 0; await LoadHitsAsync(); }
    async void More_Click(object s, RoutedEventArgs e) => await LoadHitsAsync();

    async Task LoadHitsAsync()
    {
        if (!CurseForgeSettings.HasKey) { StatusText.Text = Loc.T("MapsPage.031"); return; }
        StatusText.Text = Loc.T("Common.024");
        try
        {
            var hits = await _cf.SearchWorldsAsync(QueryBox.Text, McBox.Text, _offset);
            foreach (var h in hits) Hits.Add(h);
            _offset += hits.Count;
            MoreBtn.Visibility = hits.Count >= 20 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = Loc.T("MapsPage.032", Hits.Count);
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.025") + ex.Message; }
    }

    async void Install_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not MapHit hit) return;
        await RunAsync(Loc.T("Common.074"), async p =>
        {
            p.Report((Loc.T("MapsPage.033"), 0));
            var d = await _cf.GetWorldDownloadAsync(hit.ProjectId);
            var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ieml_map_{Guid.NewGuid():N}.zip");
            p.Report((Loc.T("Common.082", d.FileName), 0));
            await _cf.DownloadFileAsync(d.Url, tmp, d.Hash);
            var name = await _maps.ImportDownloadedAsync(_inst.Id, tmp, hit.Title, p, default);
            return Loc.T("MapsPage.021", name);
        });
    }
}

