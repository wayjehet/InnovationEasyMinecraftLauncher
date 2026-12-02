using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Services;
namespace IEML.App;

public partial class LauncherSettingsPage : UserControl
{
    public LauncherSettingsPage(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        KeyStatus.Text = CurseForgeSettings.SourceText;
        AutoUpdateBox.IsChecked = UpdateSettings.AutoCheck;
        VersionText.Text = $"Innovation Easy Minecraft Launcher  {AppInfo.Version}";
        SkinHost.Content = new SkinEditor();
        RefreshLanguages();
        Loaded += (_, _) => { ThemePackManager.Instance.Changed -= RefreshLanguages; ThemePackManager.Instance.Changed += RefreshLanguages; };
        Unloaded += (_, _) => ThemePackManager.Instance.Changed -= RefreshLanguages;
    }

    /// 資源包可能新增語言：清單跟著更新。
    void RefreshLanguages()
    {
        LangBox.ItemsSource = Loc.Languages;
        LangBox.SelectedValue = Loc.Instance.Language;
    }

    void Lang_Changed(object s, SelectionChangedEventArgs e)
    {
        if (LangBox.SelectedValue is string code) Loc.SetLanguage(code);   // 即時生效
    }

    void SaveKey_Click(object s, RoutedEventArgs e)
    {
        try
        {
            CurseForgeSettings.SetKey(KeyBox.Password);
            KeyBox.Clear();
            KeyStatus.Text = CurseForgeSettings.HasUserKey ? Loc.T("Common.030") : Loc.T("Common.031") + CurseForgeSettings.SourceText;
        }
        catch (Exception ex) { KeyStatus.Text = Loc.T("Common.032") + ex.Message; }
    }

    void AutoUpdate_Click(object s, RoutedEventArgs e) => UpdateSettings.AutoCheck = AutoUpdateBox.IsChecked == true;

    void OpenRepo_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AppInfo.Repo) { UseShellExecute = true }); }
        catch (Exception ex) { _ = Dialogs.InfoAsync(Loc.T("LauncherSettingsPage.015"), ex.Message); }
    }
}
