using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Services;
namespace IEML.App;

public partial class RoomPage : UserControl
{
    readonly EasyTierService _svc;
    bool _busy;

    public RoomPage(EasyTierService svc)
    {
        InitializeComponent();
        _svc = svc;
        _svc.StatusChanged += OnStatus;
        Unloaded += (_, _) => _svc.StatusChanged -= OnStatus;
        PeersBox.Text = string.Join(Environment.NewLine, _svc.LoadCustomPeers());
        Refresh();
    }

    void OnStatus(string s) => Dispatcher.BeginInvoke(() => StatusText.Text = s);

    void Refresh()
    {
        var room = _svc.CurrentRoom;
        NameBox.Text = room?.NetworkName ?? "";
        SecretBox.Text = room?.Secret ?? "";
        IpBox.Text = _svc.VirtualIp ?? "";
        InviteBox.Text = room is null ? "" : EasyTierService.ToInviteCode(room);
        var running = _svc.IsRunning;
        CreateBtn.IsEnabled = JoinBtn.IsEnabled = !_busy && !running;
        StopBtn.IsEnabled = running || _busy;
    }

    async Task RunAsync(EasyTierRoom room)
    {
        _busy = true; Refresh();
        try { await _svc.StartAsync(room); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.071") + ex.Message; }
        finally { _busy = false; Refresh(); }
    }

    async void Create_Click(object s, RoutedEventArgs e) => await RunAsync(_svc.CreateRoom());

    async void Join_Click(object s, RoutedEventArgs e)
    {
        if (!EasyTierService.TryParseInviteCode(JoinBox.Text, out var room))
        {
            StatusText.Text = Loc.T("RoomPage.013");
            return;
        }
        await RunAsync(room);
    }

    string SavePeers()
    {
        var (saved, ignored) = _svc.SaveCustomPeers(PeersBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        return Loc.T("RoomPage.014", saved) + (ignored > 0 ? Loc.T("RoomPage.015", ignored) : "") + "。";
    }

    void SavePeers_Click(object s, RoutedEventArgs e) => PeerResult.Text = SavePeers();

    async void TestPeers_Click(object s, RoutedEventArgs e)
    {
        var saved = SavePeers();
        PeerResult.Text = saved + Loc.T("RoomPage.016");
        try { PeerResult.Text = saved + "\n" + await _svc.TestPeersAsync(); }
        catch (Exception ex) { PeerResult.Text = saved + Loc.T("RoomPage.017") + ex.Message; }
    }

    async void Stop_Click(object s, RoutedEventArgs e)
    {
        await _svc.StopAsync();
        Refresh();
    }

    void Copy_Click(object s, RoutedEventArgs e)
    {
        var text = (s as Button)?.Tag switch
        {
            "Name" => NameBox.Text,
            "Secret" => SecretBox.Text,
            "Ip" => IpBox.Text,
            "Invite" => InviteBox.Text,
            _ => ""
        };
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); StatusText.Text = Loc.T("Common.058"); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.059") + ex.Message; }
    }
}
