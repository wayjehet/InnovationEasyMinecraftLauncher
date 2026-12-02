using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using IEML.Core.Models;
using IEML.Core.Services;

namespace IEML.App;

public sealed class GoogleDriveBackupPanel : StackPanel
{
    readonly GoogleDriveBackupService _service = new(new InstanceService());
    readonly MainViewModel _vm;
    readonly ComboBox _instances = new()
    {
        MinWidth = 240,
        DisplayMemberPath = nameof(InstanceConfig.Name),
        Margin = new Thickness(0, 0, 0, 8)
    };
    readonly ListBox _backups = new()
    {
        MinHeight = 90,
        MaxHeight = 220,
        Margin = new Thickness(0, 0, 0, 8)
    };
    readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 8)
    };
    readonly ObservableCollection<DriveBackupRecord> _items = new();
    readonly Button _connect = new();
    readonly Button _disconnect = new();
    readonly Button _create = new();
    readonly Button _refresh = new();
    readonly Button _restore = new();
    readonly Button _delete = new();
    bool _busy;

    public GoogleDriveBackupPanel(MainViewModel vm)
    {
        _vm = vm;
        Margin = new Thickness(0, 16, 0, 12);
        Children.Add(new TextBlock
        {
            Text = Loc.T("GoogleDriveBackup.001"),
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        Children.Add(Muted(Loc.T("GoogleDriveBackup.002")));

        _connect.Content = Loc.T("GoogleDriveBackup.003");
        _disconnect.Content = Loc.T("GoogleDriveBackup.004");
        _create.Content = Loc.T("GoogleDriveBackup.005");
        _refresh.Content = Loc.T("GoogleDriveBackup.006");
        _restore.Content = Loc.T("GoogleDriveBackup.007");
        _delete.Content = Loc.T("GoogleDriveBackup.008");

        _instances.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(MainViewModel.Instances)) { Source = vm });
        _instances.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(MainViewModel.SelectedInstance))
        {
            Source = vm,
            Mode = BindingMode.TwoWay
        });
        _backups.ItemsSource = _items;
        _instances.SelectionChanged += (_, _) => UpdateButtons();

        var connectRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        _connect.Click += async (_, _) => await RunAsync(ConnectAsync);
        _disconnect.Click += async (_, _) => await DisconnectAsync();
        connectRow.Children.Add(_connect);
        connectRow.Children.Add(_disconnect);
        Children.Add(connectRow);

        Children.Add(new TextBlock
        {
            Text = Loc.T("GoogleDriveBackup.009"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 6)
        });
        Children.Add(_instances);

        var backupRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _create.Click += async (_, _) => await CreateBackupAsync();
        _refresh.Click += async (_, _) => await RunAsync(RefreshAsync);
        backupRow.Children.Add(_create);
        backupRow.Children.Add(_refresh);
        Children.Add(backupRow);
        Children.Add(_backups);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal };
        _restore.Click += async (_, _) => await RestoreAsync();
        _delete.Click += async (_, _) => await DeleteAsync();
        actionRow.Children.Add(_restore);
        actionRow.Children.Add(_delete);
        Children.Add(actionRow);

        _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(_status);
        _backups.SelectionChanged += (_, _) => UpdateButtons();
        UpdateConnection();
    }

    async Task ConnectAsync()
    {
        await _service.ConnectAsync();
        UpdateConnection();
        await RefreshAsync();
        _status.Text = Loc.T("GoogleDriveBackup.010");
    }

    async Task DisconnectAsync()
    {
        if (!await Dialogs.ConfirmAsync(Loc.T("GoogleDriveBackup.004"), Loc.T("GoogleDriveBackup.011"),
                Loc.T("GoogleDriveBackup.004")))
            return;
        await RunAsync(async () =>
        {
            await _service.DisconnectAsync();
            _items.Clear();
            UpdateConnection();
            _status.Text = Loc.T("GoogleDriveBackup.012");
        });
    }

    async Task CreateBackupAsync()
    {
        if (_instances.SelectedItem is not InstanceConfig instance)
        {
            _status.Text = Loc.T("GoogleDriveBackup.013");
            return;
        }
        await RunAsync(async () =>
        {
            _status.Text = Loc.T("GoogleDriveBackup.014", instance.Name);
            var backup = await _service.CreateBackupAsync(instance.Id);
            _items.Insert(0, backup);
            _backups.SelectedItem = backup;
            _status.Text = Loc.T("GoogleDriveBackup.015", backup.Name);
        });
    }

    async Task RefreshAsync()
    {
        var items = await _service.ListBackupsAsync();
        _items.Clear();
        foreach (var item in items) _items.Add(item);
        UpdateButtons();
        _status.Text = Loc.T("GoogleDriveBackup.016", items.Count);
    }

    async Task RestoreAsync()
    {
        if (_backups.SelectedItem is not DriveBackupRecord backup) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("GoogleDriveBackup.007"),
                Loc.T("GoogleDriveBackup.017", backup.Name), Loc.T("GoogleDriveBackup.007")))
            return;

        await RunAsync(async () =>
        {
            _status.Text = Loc.T("GoogleDriveBackup.018", backup.Name);
            var instance = await _service.RestoreAsNewInstanceAsync(backup, Loc.T("GoogleDriveBackup.019"));
            await _vm.RefreshInstancesPublicAsync();
            _vm.SelectedInstance = _vm.Instances.FirstOrDefault(x => x.Id == instance.Id);
            _status.Text = Loc.T("GoogleDriveBackup.020", instance.Name);
        });
    }

    async Task DeleteAsync()
    {
        if (_backups.SelectedItem is not DriveBackupRecord backup) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("GoogleDriveBackup.008"),
                Loc.T("GoogleDriveBackup.021", backup.Name), Loc.T("GoogleDriveBackup.008")))
            return;

        await RunAsync(async () =>
        {
            await _service.DeleteBackupAsync(backup);
            _items.Remove(backup);
            _status.Text = Loc.T("GoogleDriveBackup.022", backup.Name);
        });
    }

    async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _status.Text = Loc.T("GoogleDriveBackup.023", ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateConnection();
            UpdateButtons();
        }
    }

    void UpdateConnection()
    {
        var connected = _service.HasSavedCredential;
        _connect.IsEnabled = !_busy;
        _connect.Content = connected ? Loc.T("GoogleDriveBackup.024") : Loc.T("GoogleDriveBackup.003");
        _disconnect.IsEnabled = !_busy && connected;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var connected = _service.HasSavedCredential;
        _create.IsEnabled = !_busy && connected && _instances.SelectedItem is InstanceConfig;
        _refresh.IsEnabled = !_busy && connected;
        _restore.IsEnabled = !_busy && connected && _backups.SelectedItem is DriveBackupRecord;
        _delete.IsEnabled = !_busy && connected && _backups.SelectedItem is DriveBackupRecord;
    }

    static TextBlock Muted(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 8),
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("MutedBrush")
    };
}
