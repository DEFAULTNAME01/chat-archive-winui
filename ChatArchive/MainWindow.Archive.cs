using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ChatArchive;

public sealed partial class MainWindow
{
    private string? zipPath;
    private string? outputFolder;
    private string? completedArchive;
    private CancellationTokenSource? conversion;
    private bool closeWhenFinished;

    private async void ChooseZip(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.Downloads
            };
            picker.FileTypeFilter.Add(".zip");
            if (await picker.PickSingleFileAsync() is { } file)
            {
                zipPath = file.Path;
                SourcePathText.Text = Path.GetFileName(zipPath);
                ToolTipService.SetToolTip(SourcePathText, zipPath);
                ResetResult();
                AppendArchiveLog($"已选择 ZIP · {SourcePathText.Text}");
            }
        }
        catch (Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, "无法选择 ZIP", error.Message);
        }
    }

    private async void ChooseOutput(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FolderPicker(AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            if (await picker.PickSingleFolderAsync() is { } folder)
            {
                outputFolder = folder.Path;
                OutputPathText.Text = outputFolder;
                ResetResult();
                AppendArchiveLog($"归档位置 · {outputFolder}");
            }
        }
        catch (Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, "无法选择文件夹", error.Message);
        }
    }

    private void ResetResult()
    {
        completedArchive = null;
        OpenArchiveButton.Visibility = Visibility.Collapsed;
        ArchiveStatus.IsOpen = false;
        UpdateControls();
    }

    private async void StartConversion(object sender, RoutedEventArgs args)
    {
        if (zipPath is not { } source || outputFolder is not { } parent || conversion != null)
            return;

        using var job = new CancellationTokenSource();
        conversion = job;
        ResetResult();
        ProgressText.Text = "正在读取导出文件…";
        AppendArchiveLog("开始归档");
        var progress = new Progress<string>(message =>
        {
            if (conversion == job && !job.IsCancellationRequested)
            {
                ProgressText.Text = message;
                AppendArchiveLog(message);
            }
        });
        try
        {
            var result = await Task.Run(() => ChatExport.ConvertAsync(source, parent, progress, job.Token));
            completedArchive = result.DirectoryPath;
            OpenArchiveButton.Visibility = Visibility.Visible;
            string details = $"已保存 {result.Conversations} 段对话和 {result.Attachments} 个附件。打开索引.md 浏览所有对话。";
            if (result.MissingAttachments > 0)
                details += $" 有 {result.MissingAttachments} 个附件无法匹配，已在对应对话中标记。";
            if (result.SkippedRecords > 0)
                details += $" 跳过 {result.SkippedRecords} 条缺少消息记录的会话，详情见索引。";
            AppendArchiveLog($"已写入归档 · {result.DirectoryPath}");
            ShowStatus(result.MissingAttachments > 0 || result.SkippedRecords > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "归档完成", details);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            ShowStatus(InfoBarSeverity.Informational, "已取消归档", "可再次点击开始归档。");
        }
        catch (UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "无法访问文件或文件夹", "请选择可读取的 ZIP 和有写入权限的归档位置。");
        }
        catch (Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, "归档失败", error.Message);
        }
        finally
        {
            conversion = null;
            UpdateControls();
            if (closeWhenFinished)
                Close();
        }
    }

    private void CancelConversion(object sender, RoutedEventArgs args) => RequestCancellation();

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (conversion is null)
            return;

        args.Cancel = true;
        closeWhenFinished = true;
        RequestCancellation();
    }

    private void RequestCancellation()
    {
        if (conversion is not { IsCancellationRequested: false } job)
            return;

        job.Cancel();
        CancelButton.IsEnabled = false;
        ProgressText.Text = "正在取消归档…";
        AppendArchiveLog(ProgressText.Text);
    }

    private void UpdateControls()
    {
        bool busy = conversion != null;
        ChooseZipButton.IsEnabled = !busy;
        ChooseOutputButton.IsEnabled = !busy;
        ConvertButton.IsEnabled = !busy && zipPath != null && outputFolder != null;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenArchive(object sender, RoutedEventArgs args)
    {
        if (completedArchive is not { } folder)
            return;
        try
        {
            if (!Directory.Exists(folder))
            {
                ShowStatus(InfoBarSeverity.Error, "找不到归档文件夹", folder);
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, "无法打开归档文件夹", error.Message);
        }
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        ArchiveStatus.Severity = severity;
        ArchiveStatus.Title = title;
        ArchiveStatus.Message = message;
        ArchiveStatus.IsOpen = true;
        string level = severity switch
        {
            InfoBarSeverity.Error => "错误 · ",
            InfoBarSeverity.Warning => "警告 · ",
            _ => ""
        };
        AppendArchiveLog($"{level}{title} · {message}");
    }
}
