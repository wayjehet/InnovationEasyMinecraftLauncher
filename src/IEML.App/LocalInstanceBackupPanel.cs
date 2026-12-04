using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using IEML.Core.Models;
using IEML.Core.Services;
using Microsoft.Win32;

namespace IEML.App;

public sealed class LocalInstanceBackupPanel : StackPanel
{
    readonly MainViewModel _vm;
    readonly LocalInstanceBackupService _service = new(new InstanceService());
    readonly ComboBox _instances = new()
    {
        MinWidth = 240,
        DisplayMemberPath = nameof(InstanceConfig.Name),
        Margin = new Thickness(0, 0, 0, 8)
    };
    readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0)
    };
    readonly Button _create = new();
    readonly Button _restore = new();
    bool _busy;

    public LocalInstanceBackupPanel(MainViewModel vm)
    {
        _vm = vm;
        Margin = new Thickness(0, 12, 0, 16);
        Children.Add(new TextBlock
        {
            Text = Loc.T("LocalBackupPanel.001"),
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        Children.Add(Muted(Loc.T("LocalBackupPanel.002")));
        Children.Add(new TextBlock
        {
            Text = Loc.T("LocalBackupPanel.003"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 6)
        });
        _instances.SetBinding(ItemsControl.ItemsSourceProperty,
            new Binding(nameof(MainViewModel.Instances)) { Source = vm });
        _instances.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(MainViewModel.SelectedInstance))
        {
            Source = vm,
            Mode = BindingMode.TwoWay
        });
        if (Application.Current.TryFindResource("DarkComboBox") is Style comboStyle)
            _instances.Style = comboStyle;
        Children.Add(_instances);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _create.Content = Loc.T("LocalBackupPanel.004");
        _restore.Content = Loc.T("LocalBackupPanel.005");
        _create.Margin = new Thickness(0, 0, 8, 0);
        _create.Padding = new Thickness(12, 5, 12, 5);
        _restore.Padding = new Thickness(12, 5, 12, 5);
        _create.Click += async (_, _) => await CreateBackupAsync();
        _restore.Click += async (_, _) => await RestoreBackupAsync();
        actions.Children.Add(_create);
        actions.Children.Add(_restore);
        Children.Add(actions);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(_status);
        UpdateButtons();
        _instances.SelectionChanged += (_, _) => UpdateButtons();
    }

    async Task CreateBackupAsync()
    {
        if (_instances.SelectedItem is not InstanceConfig instance)
        {
            _status.Text = Loc.T("LocalBackupPanel.006");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("LocalBackupPanel.007"),
            FileName = $"IEML-backup-{SafeFilePart(instance.Name)}-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            Filter = Loc.T("LocalBackupPanel.013"),
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        await RunAsync(async () =>
        {
            _status.Text = Loc.T("LocalBackupPanel.008", instance.Name);
            await _service.CreateBackupAsync(instance.Id, dialog.FileName);
            _status.Text = Loc.T("LocalBackupPanel.009", dialog.FileName);
        });
    }

    async Task RestoreBackupAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("LocalBackupPanel.010"),
            Filter = Loc.T("LocalBackupPanel.013"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("LocalBackupPanel.005"),
                Loc.T("LocalBackupPanel.011", System.IO.Path.GetFileName(dialog.FileName)),
                Loc.T("LocalBackupPanel.005")))
            return;

        await RunAsync(async () =>
        {
            var restored = await _service.RestoreAsNewInstanceAsync(dialog.FileName, Loc.T("LocalBackupPanel.012"));
            await _vm.RefreshInstancesPublicAsync();
            _vm.SelectedInstance = _vm.Instances.FirstOrDefault(x => x.Id == restored.Id);
            _status.Text = Loc.T("LocalBackupPanel.014", restored.Name);
        });
    }

    async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try { await action(); }
        catch (Exception ex) { _status.Text = Loc.T("LocalBackupPanel.015", ex.Message); }
        finally { _busy = false; UpdateButtons(); }
    }

    void UpdateButtons()
    {
        _create.IsEnabled = !_busy && _instances.SelectedItem is InstanceConfig;
        _restore.IsEnabled = !_busy;
    }

    static string SafeFilePart(string name)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        return name.Trim(' ', '.', '-');
    }

    static TextBlock Muted(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 4),
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("MutedBrush")
    };
}
