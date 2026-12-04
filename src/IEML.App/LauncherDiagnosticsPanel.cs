using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using IEML.Core.Services;
using Microsoft.Win32;

namespace IEML.App;

public sealed class LauncherDiagnosticsPanel : StackPanel
{
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public LauncherDiagnosticsPanel()
    {
        Margin = new Thickness(0, 12, 0, 16);
        Children.Add(new TextBlock
        {
            Text = Loc.T("LauncherDiagnostics.001"),
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        Children.Add(Muted(Loc.T("LauncherDiagnostics.002")));

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var copy = new Button { Content = Loc.T("LauncherDiagnostics.003"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) => CopyReport();
        var open = new Button { Content = Loc.T("LauncherDiagnostics.004"), Padding = new Thickness(12, 5, 12, 5) };
        open.Click += (_, _) => OpenLogFolder();
        var save = new Button { Content = Loc.T("LauncherDiagnostics.007"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => SaveReport();
        actions.Children.Add(copy);
        actions.Children.Add(open);
        actions.Children.Add(save);
        Children.Add(actions);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(_status);
    }

    void CopyReport()
    {
        try
        {
            Clipboard.SetText(BuildReport());
            _status.Text = Loc.T("LauncherDiagnostics.005");
        }
        catch (Exception ex)
        {
            _status.Text = Loc.T("LauncherDiagnostics.006", ex.Message);
        }
    }

    void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.Root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _status.Text = Loc.T("LauncherDiagnostics.006", ex.Message);
        }
    }

    void SaveReport()
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("LauncherDiagnostics.007"),
            FileName = $"IEML-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            Filter = Loc.T("LauncherDiagnostics.009"),
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, BuildReport(), new UTF8Encoding(false));
            _status.Text = Loc.T("LauncherDiagnostics.008", dialog.FileName);
        }
        catch (Exception ex)
        {
            _status.Text = Loc.T("LauncherDiagnostics.006", ex.Message);
        }
    }

    static string BuildReport()
    {
        var report = new StringBuilder();
        report.AppendLine("Innovation Easy Minecraft Launcher " + AppInfo.Version);
        report.AppendLine(Environment.OSVersion.VersionString);
        report.AppendLine(RuntimeInformation.OSArchitecture + " / " + RuntimeInformation.ProcessArchitecture);
        report.AppendLine();
        AppendLog(report, "launcher/crash.log", Path.Combine(AppPaths.Root, "crash.log"));
        AppendLog(report, "launcher/install.log", Path.Combine(AppPaths.Root, "install.log"));

        var updateRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InnovationEasyLauncher", "update");
        if (Directory.Exists(updateRoot))
        {
            var logDirectories = Directory.EnumerateDirectories(updateRoot)
                .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Take(5);
            foreach (var directory in logDirectories)
            {
                var path = Path.Combine(directory, "apply-update.log");
                var relative = Path.GetRelativePath(updateRoot, directory).Replace('\\', '/');
                AppendLog(report, "update/" + relative + "/apply-update.log", path);
            }
        }
        return report.ToString();
    }

    static void AppendLog(StringBuilder report, string name, string path)
    {
        if (!File.Exists(path)) return;
        const int maxBytes = 500_000;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var truncated = stream.Length > maxBytes;
        if (truncated) stream.Position = stream.Length - maxBytes;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (truncated) text = "[earlier log content omitted]\r\n" + text;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        text = Regex.Replace(text,
            @"(?i)(access[_-]?token|refresh[_-]?token|client[_-]?secret|authorization|password)\s*([=:]\s*|\s+)(?:""[^""]*""|'[^']*'|[^\s,;]+)",
            "$1=[redacted]");
        text = Regex.Replace(text,
            @"(?i)(access[_-]?token|refresh[_-]?token|client[_-]?secret|authorization|password)([""']?\s*[:=]\s*[""']?)([^""'\s,;}\]]+)",
            "$1$2[redacted]");
        text = Regex.Replace(text, @"(?i)\bBearer\s+[A-Za-z0-9._~+/-]+=*", "Bearer [redacted]");
        report.AppendLine("=== " + name + " ===");
        report.AppendLine(text);
        report.AppendLine();
    }

    static TextBlock Muted(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 4),
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("MutedBrush")
    };
}
