using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ChatArchive;

public sealed partial class MainWindow
{
    private const int ArchiveLogLimit = 300;
    private readonly Queue<string> archiveLog = new();
    private bool archiveLogScrollQueued;

    private void ArchiveLogToggled(object sender, RoutedEventArgs args)
    {
        ArchiveLogPanel.Visibility = ArchiveLogSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (ArchiveLogSwitch.IsOn)
        {
            FitArchiveLog();
            RefreshArchiveLog(followLatest: true);
        }
    }

    private void ResizeArchiveLog(object sender, SizeChangedEventArgs args) => FitArchiveLog();

    private void FitArchiveLog()
    {
        if (ArchiveLogPanel.Visibility == Visibility.Collapsed)
            return;

        var padding = ArchivePageBody.Padding;
        double available = ArchivePage.ActualHeight - ArchiveForm.ActualHeight
            - ArchivePageContent.Spacing - padding.Top - padding.Bottom;
        ArchiveLogPanel.Height = Math.Max(ArchiveLogPanel.MinHeight, available);
    }

    private void AppendArchiveLog(string message)
    {
        archiveLog.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");
        if (archiveLog.Count > ArchiveLogLimit)
            archiveLog.Dequeue();

        if (ArchiveLogPanel.Visibility == Visibility.Visible)
        {
            bool atEnd = ArchiveLogScroll.ScrollableHeight - ArchiveLogScroll.VerticalOffset < 2;
            RefreshArchiveLog(followLatest: atEnd);
        }
    }

    private void RefreshArchiveLog(bool followLatest)
    {
        if (archiveLog.Count == 0)
            return;

        ArchiveLogText.Text = string.Join(Environment.NewLine, archiveLog);
        if (followLatest && !archiveLogScrollQueued)
        {
            archiveLogScrollQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                archiveLogScrollQueued = false;
                ArchiveLogScroll.ChangeView(null, ArchiveLogScroll.ScrollableHeight, null, disableAnimation: true);
            });
        }
    }
}
