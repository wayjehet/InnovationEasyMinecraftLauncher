using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

/// 下載頁「內容」分頁：點搜尋結果 → 項目詳情頁（所有版本，目前只支援 Modrinth）。
public partial class DownloadStageControl
{
    void InitDetail()
    {
        Detail.BackRequested += () =>
        {
            Detail.Visibility = Visibility.Collapsed;
            Motion.FadeSlideIn(ResultsList, -10, 180);
        };
    }

    async void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not ContentHit hit) return;
        ResultsList.SelectedItem = null; // 清掉選取，返回後可再點同一項
        var source = (SourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Modrinth";
        IVersionSource? src = source == "CurseForge" ? _curseForge : _modrinth as IVersionSource;
        if (src is null) return;
        Detail.Visibility = Visibility.Visible;
        Motion.FadeSlideIn(Detail, 10, 200);
        await Detail.ShowAsync(src, hit, _targetInstance);
    }
}
