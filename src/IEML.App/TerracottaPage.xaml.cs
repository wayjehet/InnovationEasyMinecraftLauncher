using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using IEML.Core.Services;
namespace IEML.App;

public partial class TerracottaPage : UserControl
{
    readonly TerracottaService _svc;

    public TerracottaPage(TerracottaService svc)
    {
        InitializeComponent();
        _svc = svc;
        _svc.StateChanged += OnState;
        _svc.StatusChanged += OnStatus;
        Unloaded += (_, _) => { _svc.StateChanged -= OnState; _svc.StatusChanged -= OnStatus; };
        MemberList.PreviewMouseWheel += ForwardWheel;
        if (_svc.Current is not null) Show(_svc.Current);
    }

    /// ListBox 自己的 ScrollViewer 會吃掉滾輪事件：滑鼠停在清單上時整頁就捲不動，所以把事件轉給外層。
    static void ForwardWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not FrameworkElement { Parent: UIElement parent }) return;
        e.Handled = true;
        parent.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    void OnState(TerracottaState s) => Dispatcher.BeginInvoke(() => Show(s));
    void OnStatus(string s) => Dispatcher.BeginInvoke(() => InfoText.Text = s);

    static string Describe(TerracottaState s) => s.State switch
    {
        "waiting" => Loc.T("TerracottaPage.012"),
        "host-scanning" => Loc.T("TerracottaPage.013"),
        "host-starting" => Loc.T("TerracottaPage.014"),
        "host-ok" => Loc.T("TerracottaPage.015"),
        "guest-connecting" => Loc.T("TerracottaPage.016"),
        "guest-starting" => Loc.T("TerracottaPage.017", s.Difficulty ?? Loc.T("TerracottaPage.028")),
        "guest-ok" => Loc.T("TerracottaPage.018"),
        "exception" => s.ExceptionType switch
        {
            0 => Loc.T("TerracottaPage.019"),
            1 => Loc.T("TerracottaPage.020"),
            2 => Loc.T("TerracottaPage.021"),
            3 => Loc.T("TerracottaPage.022"),
            4 => Loc.T("TerracottaPage.023"),
            5 => Loc.T("TerracottaPage.024"),
            _ => Loc.T("TerracottaPage.025")
        } + Loc.T("TerracottaPage.026"),
        "stopped" => Loc.T("TerracottaPage.027"),
        _ => s.State
    };

    void Show(TerracottaState s)
    {
        StateText.Text = Describe(s);
        RoomBox.Text = s.Room ?? "";
        RoomRow.Visibility = string.IsNullOrEmpty(s.Room) ? Visibility.Collapsed : Visibility.Visible;
        UrlBox.Text = s.Url ?? "";
        UrlRow.Visibility = string.IsNullOrEmpty(s.Url) ? Visibility.Collapsed : Visibility.Visible;
        MemberList.ItemsSource = s.Profiles.Select(p => $"{p.Name}  [{p.Kind}]").ToList();
        var idle = s.State is "waiting" or "stopped";
        HostBtn.IsEnabled = JoinBtn.IsEnabled = idle;
    }

    string? Player => string.IsNullOrWhiteSpace(PlayerBox.Text) ? null : PlayerBox.Text.Trim();

    async void Host_Click(object s, RoutedEventArgs e)
    {
        try { InfoText.Text = ""; await _svc.StartHostAsync(Player); }
        catch (Exception ex) { InfoText.Text = Loc.T("Common.071") + ex.Message; }
    }

    async void Join_Click(object s, RoutedEventArgs e)
    {
        try { InfoText.Text = ""; await _svc.StartGuestAsync(CodeBox.Text, Player); }
        catch (Exception ex) { InfoText.Text = Loc.T("Common.071") + ex.Message; }
    }

    async void Reset_Click(object s, RoutedEventArgs e)
    {
        try { await _svc.ResetAsync(); }
        catch (Exception ex) { InfoText.Text = Loc.T("Common.071") + ex.Message; }
    }

    void CopyRoom_Click(object s, RoutedEventArgs e) => Copy(RoomBox.Text);
    void CopyUrl_Click(object s, RoutedEventArgs e) => Copy(UrlBox.Text);

    void Copy(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); InfoText.Text = Loc.T("Common.058"); }
        catch (Exception ex) { InfoText.Text = Loc.T("Common.059") + ex.Message; }
    }

    void Link_Navigate(object s, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
        e.Handled = true;
    }
}
