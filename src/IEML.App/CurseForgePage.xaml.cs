using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

public partial class CurseForgePage : UserControl
{
    readonly CurseForgeService _svc;
    readonly InstanceConfig? _inst;
    bool _busy;
    public ObservableCollection<ContentHit> Results { get; } = new();

    public CurseForgePage(IInstanceService instances, InstanceConfig? inst)
    {
        _svc = new CurseForgeService(instances);
        _inst = inst;
        InitializeComponent(); DataContext = this;
        Info.Text = inst is null
            ? Loc.T("CurseForgePage.004")
            : Loc.T("CurseForgePage.005", inst.Name, inst.McVersion, inst.Loader);
        StatusText.Text = CurseForgeSettings.SourceText + (CurseForgeSettings.HasKey ? Loc.T("CurseForgePage.006") : Loc.T("CurseForgePage.007"));
    }

    ContentKind Kind => Enum.Parse<ContentKind>((string)((ComboBoxItem)KindBox.SelectedItem).Tag);

    void SaveKey_Click(object s, RoutedEventArgs e)
    {
        try
        {
            CurseForgeSettings.SetKey(KeyBox.Password);
            KeyBox.Clear();
            StatusText.Text = CurseForgeSettings.HasUserKey ? Loc.T("Common.030") : Loc.T("Common.031") + CurseForgeSettings.SourceText;
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.032") + ex.Message; }
    }

    async void Search_Click(object s, RoutedEventArgs e)
    {
        if (!CurseForgeSettings.HasKey) { StatusText.Text = Loc.T("CurseForgePage.008"); return; }
        var kind = Kind;
        if (_inst is null && kind != ContentKind.Modpack) { StatusText.Text = Loc.T("Common.023"); return; }
        StatusText.Text = Loc.T("Common.024");
        try
        {
            var hits = await _svc.SearchAsync(QueryBox.Text, kind, kind == ContentKind.Modpack ? "" : _inst!.McVersion,
                kind == ContentKind.Modpack ? null : _inst!.Loader);
            Results.Clear(); foreach (var h in hits) Results.Add(h);
            StatusText.Text = Loc.T("CurseForgePage.009", hits.Count);
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.025") + ex.Message; }
    }

    IProgress<(string Stage, double Percent)> MakeProgress(string title) =>
        new Progress<(string Stage, double Percent)>(p => { StatusText.Text = $"{title}：{p.Stage}"; Bar.Value = Math.Clamp(p.Percent, 0, 100); });

    void ShowManual(CfInstallResult r)
    {
        if (r.ManualFiles.Count == 0) return;
        _ = Dialogs.InfoAsync(Loc.T("CurseForgePage.010"),
            Loc.T("CurseForgePage.011", r.ManualFiles.Count) +
            string.Join("\n", r.ManualFiles.Take(12)) + (r.ManualFiles.Count > 12 ? "\n…" : ""));
    }

    async void Install_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not ContentHit hit) return;
        if (_busy) { StatusText.Text = Loc.T("CurseForgePage.012"); return; }
        _busy = true; Bar.Value = 0; Bar.Visibility = Visibility.Visible;
        try
        {
            var prog = MakeProgress(hit.Title);
            if (hit.Kind == ContentKind.Modpack)
            {
                var r = await _svc.InstallModpackAsync(hit.ProjectId, prog);
                StatusText.Text = Loc.T("CurseForgePage.013", r.PackName, r.Installed);
                ShowManual(r);
            }
            else
            {
                if (_inst is null) { StatusText.Text = Loc.T("Common.023"); return; }
                var r = await _svc.InstallFileAsync(_inst.Id, hit.ProjectId, hit.Kind, prog);
                StatusText.Text = Loc.T("CurseForgePage.014", hit.Title, string.Join("、", r.Files));
            }
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.028") + ex.Message; }
        finally { _busy = false; Bar.Visibility = Visibility.Collapsed; }
    }

    async void Import_Click(object s, RoutedEventArgs e)
    {
        if (_busy) { StatusText.Text = Loc.T("CurseForgePage.012"); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("CurseForgePage.015"),
            Filter = Loc.T("Common.033")
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        _busy = true; Bar.Value = 0; Bar.Visibility = Visibility.Visible;
        try
        {
            var r = await _svc.ImportLocalAsync(dlg.FileName, MakeProgress(System.IO.Path.GetFileName(dlg.FileName)));
            StatusText.Text = Loc.T("Common.026", r.PackName) + (r.Installed > 0 ? Loc.T("CurseForgePage.016", r.Installed) : "");
            ShowManual(r);
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.029") + ex.Message; }
        finally { _busy = false; Bar.Visibility = Visibility.Collapsed; }
    }
}
