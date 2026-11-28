using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

public partial class AccountPage : UserControl
{
    readonly IAccountService _svc;
    public AccountPage(IAccountService svc)
    {
        _svc = svc; InitializeComponent();
        Loaded += async (_, _) => await ReloadAsync();
    }

    Account? Selected => AccList.SelectedItem as Account;

    async Task ReloadAsync()
    {
        var keep = Selected?.Id;
        var list = await _svc.ListAsync();
        AccList.ItemsSource = list;
        AccList.SelectedItem = list.FirstOrDefault(a => a.Id == keep);
    }

    void AccList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (Selected is { Type: AccountType.Offline } a) NameBox.Text = a.Name;
    }

    async void AddOffline_Click(object s, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var err = AccountNames.Validate(name);
        if (err != null) { StatusText.Text = err; return; }
        var existing = (await _svc.ListAsync()).Any(a => a.Type == AccountType.Offline && a.Name == name);
        if (existing) { StatusText.Text = Loc.T("Common.001"); return; }
        try { await _svc.AddOfflineAsync(name); StatusText.Text = Loc.T("AccountPage.006", name); await ReloadAsync(); }
        catch (Exception ex) { StatusText.Text = Loc.T("AccountPage.007") + ex.Message; }
    }

    async void AddMs_Click(object s, RoutedEventArgs e)
    {
        StatusText.Text = Loc.T("Common.002");
        try { var a = await _svc.AddMicrosoftAsync(); StatusText.Text = Loc.T("Common.003", a.Name); await ReloadAsync(); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.004") + ex.Message; }
    }

    async void Rename_Click(object s, RoutedEventArgs e)
    {
        if (Selected is null) { StatusText.Text = Loc.T("AccountPage.008"); return; }
        try { await AccountNames.RenameOfflineAsync(Selected.Id, NameBox.Text.Trim()); StatusText.Text = Loc.T("AccountPage.009"); await ReloadAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    async void Delete_Click(object s, RoutedEventArgs e)
    {
        if (Selected is null) { StatusText.Text = Loc.T("AccountPage.008"); return; }
        if (!await Dialogs.ConfirmAsync(Loc.T("Common.005"), Loc.T("Common.006", Selected.Name), Loc.T("Common.007"))) return;
        if (Selected is null) return;
        try { await _svc.RemoveAsync(Selected.Id); StatusText.Text = Loc.T("AccountPage.010"); await ReloadAsync(); }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.008") + ex.Message; }
    }
}
