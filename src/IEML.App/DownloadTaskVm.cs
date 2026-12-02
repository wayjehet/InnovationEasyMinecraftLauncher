using System.ComponentModel;
using IEML.Core.Services;
using IEML.Core.Services.Download;
namespace IEML.App;

/// 下載任務在列表上的樣子（包住引擎的 DownloadTask；畫面用計時器定期 Refresh，不用逐筆接事件）。
public sealed class DownloadTaskVm : INotifyPropertyChanged
{
    public DownloadTask Job { get; }
    public DownloadTaskVm(DownloadTask job) { Job = job; }

    public string Title => Job.Title;
    public string SourceText => string.IsNullOrEmpty(Job.Group) ? Job.Source : $"{Job.Source} · {Job.Group}";
    public double Percent => Job.State == DownloadState.Completed ? 100 : Job.Percent;

    public bool CanPause => Job.State is DownloadState.Queued or DownloadState.Running;
    public bool CanResume => Job.State == DownloadState.Paused;
    public bool CanCancel => Job.State is DownloadState.Queued or DownloadState.Running or DownloadState.Paused;
    public bool CanRetry => Job.State is DownloadState.Failed or DownloadState.Canceled;

    public string StatusText => Job.State switch
    {
        DownloadState.Queued => Loc.T("DownloadStageControl.029"),
        DownloadState.Paused => Loc.T("DownloadStageControl.030"),
        DownloadState.Completed => Loc.T("DownloadStageControl.031"),
        DownloadState.Failed => Loc.T("DownloadStageControl.032", Job.Error ?? ""),
        DownloadState.Canceled => Loc.T("DownloadStageControl.033"),
        _ => Job.BytesTotal > 0
            ? Loc.T("DownloadStageControl.034", Job.Percent, Bytes(Job.BytesDone), Bytes(Job.BytesTotal), Bytes(Job.SpeedBps))
            : Loc.T("DownloadStageControl.035", Bytes(Job.BytesDone), Bytes(Job.SpeedBps)),
    };

    static string Bytes(double b)
    {
        string[] u = { "B", "KB", "MB", "GB" };
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return $"{b:0.#} {u[i]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// 通知所有屬性重新讀取。
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
