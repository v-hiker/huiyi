using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HuiYi.App;

public partial class MainWindow
{
    private string? activeLyricLineId;
    private int lastScrolledLyricIndex = -1;
    private bool lyricFollowPaused;
    private bool suppressScrollSync;
    private bool updatingAudioSlider;

    /// Binary searches a monotonically non-decreasing list of utterance start times (seconds).
    /// Returns the last index whose timestamp is &lt;= seconds + 0.15, or -1 if empty / before first line
    /// (unless `clampToFirst` is true, in which case index 0 is returned).
    internal static int FindActiveLineIndex(IReadOnlyList<double> timestamps, double seconds, bool clampToFirst = false)
    {
        if (timestamps.Count == 0) return -1;
        var target = seconds + 0.18;
        if (timestamps[0] > target) return clampToFirst ? 0 : -1;

        var lo = 0;
        var hi = timestamps.Count - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo + 1) / 2;
            if (timestamps[mid] <= target) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    private static int FindActiveLineIndex(IReadOnlyList<LineVM> items, double seconds, bool clampToFirst = false)
    {
        if (items.Count == 0) return -1;
        var target = seconds + 0.18;
        if (items[0].T > target) return clampToFirst ? 0 : -1;

        var lo = 0;
        var hi = items.Count - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo + 1) / 2;
            if (items[mid].T <= target) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    private void ResetLyricSyncState()
    {
        foreach (var vm in lines) vm.IsPlayingActive = false;
        activeLyricLineId = null;
        lastScrolledLyricIndex = -1;
        lyricFollowPaused = false;
        if (AudioFollowBtn != null) AudioFollowBtn.Visibility = Visibility.Collapsed;
        ClearAudioPreview();
    }

    private void ClearAudioPreview()
    {
        if (AudioPreviewWho == null) return;
        AudioPreviewWho.Text = "";
        AudioPreviewTime.Text = "";
        AudioPreviewText.Text = "";
    }

    private void SetAudioPreview(LineVM vm)
    {
        if (AudioPreviewWho == null) return;
        AudioPreviewWho.Text = vm.Who;
        AudioPreviewWho.Foreground = vm.WhoBrush;
        AudioPreviewTime.Text = vm.Time;
        AudioPreviewText.Text = ShortSnippet(vm.Src, 120);
    }

    private double TimelineDurationSeconds()
    {
        if (audioPlayer.IsLoaded && audioPlayer.DurationSeconds > 0.1)
            return audioPlayer.DurationSeconds;
        return Math.Max(1.0, lines.LastOrDefault()?.T ?? 0);
    }

    private LineVM? ResolveAnchorLineForTime(double seconds)
    {
        var shown = DisplayedLines;
        if (shown.Count == 0) return null;
        if (activeLyricLineId != null && shown.FirstOrDefault(l => l.Id == activeLyricLineId) is { } active)
            return active;
        var idx = FindActiveLineIndex(shown, seconds, clampToFirst: true);
        return idx >= 0 ? shown[idx] : shown[0];
    }

    /// Shows the bottom synced-lyrics &amp; timeline bar for both single and merged meetings,
    /// whether or not a local audio recording exists.
    private void UpdateTimelineBarState()
    {
        if (AudioReplayBar == null) return;
        var hasAudio = currentAudioPath != null && audioPlayer.IsLoaded;
        var hasLines = lines.Count > 0;
        AudioReplayBar.Visibility = hasAudio || hasLines ? Visibility.Visible : Visibility.Collapsed;
        AudioPlayBtn.Visibility = hasAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioDeleteBtn.Visibility = hasAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioTrimBtn.Visibility = selected != model.LiveSessionId && (hasAudio || hasLines) ? Visibility.Visible : Visibility.Collapsed;
        AudioTrimBtn.IsEnabled = !trimmingAudio && selected != model.LiveSessionId && (hasAudio || hasLines);

        if (!hasAudio && hasLines)
        {
            AudioFollowBtn.Visibility = Visibility.Collapsed;
            var dur = TimelineDurationSeconds();
            var shown = DisplayedLines;
            var previewVm = (activeLyricLineId != null ? shown.FirstOrDefault(l => l.Id == activeLyricLineId) : null)
                ?? FirstVisibleLine()
                ?? shown.FirstOrDefault();

            updatingAudioSlider = true;
            try
            {
                AudioSlider.Maximum = dur;
                var val = previewVm != null ? Math.Clamp(previewVm.T, 0, dur) : Math.Clamp(AudioSlider.Value, 0, dur);
                AudioSlider.Value = val;
                AudioClockText.Text = $"{TranscriptExport.Clock(val)} / {TranscriptExport.Clock(dur)}";
            }
            finally
            {
                updatingAudioSlider = false;
            }
            if (previewVm != null) SetAudioPreview(previewVm);
            else ClearAudioPreview();
        }
        else if (hasAudio && activeLyricLineId == null && hasLines)
        {
            SyncActiveLyric(audioPlayer.PositionSeconds, scrollIntoView: false, clampToFirst: true);
        }
    }

    private void SyncActiveLyric(double seconds, bool scrollIntoView, bool clampToFirst = false, bool forceScroll = false)
    {
        var shown = DisplayedLines;
        var idx = FindActiveLineIndex(shown, seconds, clampToFirst);
        var nextVm = idx >= 0 ? shown[idx] : null;
        var nextId = nextVm?.Id;

        if (activeLyricLineId != nextId)
        {
            if (activeLyricLineId != null)
            {
                var prev = lines.FirstOrDefault(l => l.Id == activeLyricLineId);
                if (prev != null) prev.IsPlayingActive = false;
            }
            activeLyricLineId = nextId;
            if (nextVm != null) nextVm.IsPlayingActive = true;
        }
        else if (nextVm != null && !nextVm.IsPlayingActive)
        {
            nextVm.IsPlayingActive = true;
        }

        if (nextVm != null) SetAudioPreview(nextVm);
        else ClearAudioPreview();

        if (scrollIntoView && idx >= 0 && (!lyricFollowPaused || forceScroll) && (forceScroll || idx != lastScrolledLyricIndex))
        {
            lastScrolledLyricIndex = idx;
            ScrollLineIntoView(idx);
        }
    }

    private void ScrollLineIntoView(int index)
    {
        var shown = DisplayedLines;
        if (index < 0 || index >= shown.Count) return;
        var sv = FindVisualChild<ScrollViewer>(LinesList);
        var vsp = FindVisualChild<VirtualizingStackPanel>(LinesList);
        if (sv == null || vsp == null) return;

        suppressScrollSync = true;
        vsp.BringIndexIntoViewPublic(index);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            try
            {
                if (index >= DisplayedLines.Count) return;
                if (LinesList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                {
                    var topInViewport = container.TranslatePoint(new Point(0, 0), sv).Y;
                    var desired = Math.Clamp(sv.VerticalOffset + topInViewport - sv.ViewportHeight * 0.35, 0, sv.ScrollableHeight);
                    sv.ScrollToVerticalOffset(desired);
                    sv.UpdateLayout();
                }
            }
            finally
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => suppressScrollSync = false));
            }
        }));
    }

    private LineVM? FirstVisibleLine()
    {
        var sv = FindVisualChild<ScrollViewer>(LinesList);
        var shown = DisplayedLines;
        if (sv == null || shown.Count == 0) return null;

        LineVM? fallback = null;
        for (var i = 0; i < shown.Count; i++)
        {
            if (LinesList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            var y = container.TranslatePoint(new Point(0, 0), sv).Y;
            if (y + container.ActualHeight >= 0 && fallback == null)
                fallback = shown[i];
            if (y >= -4)
                return shown[i];
        }
        return fallback;
    }

    private void LinesScrollViewer_UserScroll(object sender, MouseWheelEventArgs e)
    {
        if (audioPlayer.IsPlaying)
        {
            lyricFollowPaused = true;
            AudioFollowBtn.Visibility = Visibility.Visible;
        }
    }

    private void LinesScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (suppressScrollSync || Math.Abs(e.VerticalChange) < 0.5) return;
        if (audioPlayer.IsPlaying && !draggingAudioSlider)
        {
            lyricFollowPaused = true;
            AudioFollowBtn.Visibility = Visibility.Visible;
            return;
        }
        if (currentAudioPath == null && !draggingAudioSlider && !updatingAudioSlider && DisplayedLines.Count > 0)
        {
            if (FirstVisibleLine() is { } vm)
            {
                var dur = TimelineDurationSeconds();
                updatingAudioSlider = true;
                try
                {
                    AudioSlider.Maximum = dur;
                    AudioSlider.Value = Math.Clamp(vm.T, 0, dur);
                    AudioClockText.Text = $"{TranscriptExport.Clock(AudioSlider.Value)} / {TranscriptExport.Clock(dur)}";
                }
                finally
                {
                    updatingAudioSlider = false;
                }
                SetAudioPreview(vm);
            }
        }
    }

    private void AudioFollow_Click(object sender, RoutedEventArgs e) => ResumeLyricFollow();
    private void AudioPreview_Click(object sender, MouseButtonEventArgs e) => ResumeLyricFollow();

    private void ResumeLyricFollow()
    {
        lyricFollowPaused = false;
        AudioFollowBtn.Visibility = Visibility.Collapsed;
        var shown = DisplayedLines;
        if (activeLyricLineId == null) return;
        for (var i = 0; i < shown.Count; i++)
        {
            if (shown[i].Id == activeLyricLineId)
            {
                lastScrolledLyricIndex = i;
                ScrollLineIntoView(i);
                return;
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
