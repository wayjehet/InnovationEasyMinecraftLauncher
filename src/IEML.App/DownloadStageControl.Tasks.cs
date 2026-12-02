using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IEML.Core.Services;
using IEML.Core.Services.Download;
namespace IEML.App;

// 下載中心的「下載任務」分頁：列出下載管理器裡的所有任務，可暫停／繼續／取消／重試／清除已完成。
public partial class DownloadStageControl
{
    readonly ObservableCollection<DownloadTaskVm> _taskVms = new();
    readonly DispatcherTimer _taskTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    void InitTasks()
    {
        TaskList.ItemsSource = _taskVms;
        _taskTimer.Tick += (_, _) => RefreshTasks();
        Loaded += (_, _) => { _taskTimer.Start(); RefreshTasks(); };
        Unloaded += (_, _) => _taskTimer.Stop();
    }

    /// 和下載管理器同步（新增／移除任務），並刷新進度；分頁頭的數字是還沒結束的任務數。
    void RefreshTasks()
    {
        var snap = DownloadManager.Instance.Snapshot();
        var set = new HashSet<DownloadTask>(snap);
        for (int i = _taskVms.Count - 1; i >= 0; i--)
            if (!set.Contains(_taskVms[i].Job)) _taskVms.RemoveAt(i);
        var have = new HashSet<DownloadTask>(_taskVms.Select(v => v.Job));
        foreach (var t in snap) if (!have.Contains(t)) _taskVms.Add(new DownloadTaskVm(t));
        if (TasksPanel.Visibility == Visibility.Visible) foreach (var v in _taskVms) v.Refresh();

        int active = snap.Count(t => t.State is DownloadState.Queued or DownloadState.Running or DownloadState.Paused);
        var head = Loc.T("DownloadStageControl.020");
        TasksTab.Content = active > 0 ? $"{head} ({active})" : head;
        TasksEmpty.Visibility = _taskVms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static DownloadTask? JobOf(object sender) => ((sender as FrameworkElement)?.Tag as DownloadTaskVm)?.Job;

    void PauseAll_Click(object sender, RoutedEventArgs e) { DownloadManager.Instance.PauseAll(); RefreshTasks(); }
    void ResumeAll_Click(object sender, RoutedEventArgs e) { DownloadManager.Instance.ResumeAll(); RefreshTasks(); }
    void ClearFinished_Click(object sender, RoutedEventArgs e) { DownloadManager.Instance.ClearFinished(); RefreshTasks(); }
    void TaskPause_Click(object sender, RoutedEventArgs e) { if (JobOf(sender) is { } t) DownloadManager.Instance.Pause(t); RefreshTasks(); }
    void TaskResume_Click(object sender, RoutedEventArgs e) { if (JobOf(sender) is { } t) DownloadManager.Instance.Resume(t); RefreshTasks(); }
    void TaskCancel_Click(object sender, RoutedEventArgs e) { if (JobOf(sender) is { } t) DownloadManager.Instance.Cancel(t); RefreshTasks(); }
    void TaskRetry_Click(object sender, RoutedEventArgs e) { if (JobOf(sender) is { } t) DownloadManager.Instance.Retry(t); RefreshTasks(); }
}
