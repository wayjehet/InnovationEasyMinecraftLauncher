using System.IO;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Services;
namespace IEML.App;

public partial class JavaPickerPanel : UserControl
{
    readonly JavaService _svc = new();
    readonly string _mc;

    /// 使用者選的路徑；null 代表「自動」（關閉結果為 true 時才有意義）。
    public string? SelectedPath { get; private set; }

    readonly Action<bool> _close;

    public JavaPickerPanel(string mcVersion, Action<bool> close)
    {
        InitializeComponent();
        _mc = mcVersion; _close = close;
        Loaded += async (_, _) => await LoadAsync(false);
    }

    async Task LoadAsync(bool refresh)
    {
        InfoText.Text = Loc.T("JavaPickerPanel.001");
        try
        {
            var req = await _svc.GetRequiredMajorAsync(_mc);
            var list = await _svc.DetectLocalAsync(refresh);
            List.ItemsSource = list;
            var has = list.Any(j => j.Major == req);
            InfoText.Text = Loc.T("JavaPickerPanel.006", (_mc.Length == 0 ? Loc.T("JavaPickerPanel.012") : _mc), req) +
                            (has ? Loc.T("JavaPickerPanel.007") : list.Any(j => j.Major > req) ? Loc.T("JavaPickerPanel.008") : Loc.T("JavaPickerPanel.009"));
        }
        catch (Exception ex) { InfoText.Text = Loc.T("JavaPickerPanel.010") + ex.Message; }
    }

    void Cancel_Click(object s, RoutedEventArgs e) => _close(false);

    async void Refresh_Click(object s, RoutedEventArgs e) => await LoadAsync(true);

    void Auto_Click(object s, RoutedEventArgs e) { SelectedPath = null; _close(true); }

    void Pick_Click(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not JavaInstall j) { InfoText.Text = Loc.T("JavaPickerPanel.011"); return; }
        SelectedPath = j.Path; _close(true);
    }

    void List_DoubleClick(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (List.SelectedItem is JavaInstall j) { SelectedPath = j.Path; _close(true); }
    }
}
