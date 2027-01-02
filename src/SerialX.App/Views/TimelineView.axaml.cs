using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SerialX.App.Models;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class TimelineView : UserControl
{
    private NotifyCollectionChangedEventHandler? _rowsChangedHandler;
    private ScrollViewer? _listScrollViewer;
    private bool _scrollPending;
    private bool _scrolling;
    private bool _scrollHooked;
    private bool _stickToBottom = true;

    public TimelineView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        TimelineList.LayoutUpdated += (_, _) => ScrollToBottomIfFollowing();
        AddHandler(PointerWheelChangedEvent, OnListWheel, RoutingStrategies.Tunnel);
    }

    private void OnListWheel(object? sender, PointerWheelEventArgs e)
    {
        // 向上滚轮表示查看历史，暂停跟随；向下滚轮恢复跟随。
        if (e.Delta.Y > 0)
            _stickToBottom = false;
        else if (e.Delta.Y < 0)
            _stickToBottom = true;
    }

    private void OnListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // 虚拟化列表实现更靠后的行后会增大 Extent；在此补齐滚动直至真正到底。
        if (_stickToBottom && !_scrolling)
            ScrollToBottomIfFollowing();
    }

    private void ScrollToBottomIfFollowing()
    {
        if (!_stickToBottom || _scrolling || ViewModel is not { Rows.Count: > 0 })
            return;

        _listScrollViewer ??= TimelineList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        ScrollViewer? sv = _listScrollViewer;
        if (sv is null)
            return;

        if (!_scrollHooked)
        {
            sv.ScrollChanged += OnListScrollChanged;
            _scrollHooked = true;
        }

        _scrolling = true;
        try
        {
            sv.ScrollToEnd();
        }
        finally
        {
            _scrolling = false;
        }
    }

    private TimelineViewModel? ViewModel => DataContext as TimelineViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_rowsChangedHandler is not null && _rowsChangedHandler.Target is TimelineViewModel oldVm)
            oldVm.Rows.CollectionChanged -= _rowsChangedHandler;

        _rowsChangedHandler = null;
        if (DataContext is TimelineViewModel vm)
        {
            _rowsChangedHandler = (_, args) =>
            {
                if (args.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
                    ScheduleScrollToBottom();
            };
            vm.Rows.CollectionChanged += _rowsChangedHandler;
            _stickToBottom = true;
            ScheduleScrollToBottom();
        }
    }

    /// <summary>滚动条始终贴底，显示最新一条；合并同一 UI 帧内的多次变更，并在布局完成后执行以使用最新 Extent。</summary>
    private void ScheduleScrollToBottom()
    {
        if (_scrollPending)
            return;
        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            ScrollToBottomIfFollowing();
        }, DispatcherPriority.Loaded);
    }

    private void OnTogglePause(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            vm.IsPaused = !vm.IsPaused;
    }

    private void OnLoadDemo(object? sender, RoutedEventArgs e)
    {
        ViewModel?.LoadSyntheticFrames(100_000, TimeSpan.FromMilliseconds(1));
    }

    private async void OnCopySelected(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        string text = TimelineViewModel.BuildCopyText(vm.SelectedRow);
        if (string.IsNullOrEmpty(text))
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
    }

    private async void OnExportCsv(object? sender, RoutedEventArgs e) =>
        await ExportAsync("serialx-log", "csv", vm => vm.BuildCsv()).ConfigureAwait(true);

    private async void OnExportHex(object? sender, RoutedEventArgs e) =>
        await ExportAsync("serialx-frames", "txt", vm => vm.BuildHexDump()).ConfigureAwait(true);

    /// <summary>导出到运行目录下的 export 文件夹，按时间戳命名，避免覆盖。</summary>
    private static string ExportDirectory => Path.Combine(AppContext.BaseDirectory, "export");

    private async Task ExportAsync(string prefix, string extension, Func<TimelineViewModel, string> buildText)
    {
        if (DataContext is not TimelineViewModel vm)
            return;

        Directory.CreateDirectory(ExportDirectory);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(ExportDirectory, $"{prefix}-{stamp}.{extension}");
        await File.WriteAllTextAsync(path, buildText(vm), new UTF8Encoding(false)).ConfigureAwait(true);
        vm.LastExportMessage = $"已导出：{path}";
    }

    private async void OnStartRecording(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { } storage)
            return;

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "开始抓包录制",
            SuggestedFileName = "serialx-capture.sxcap",
            FileTypeChoices = [new FilePickerFileType("SerialX 抓包") { Patterns = ["*.sxcap"] }],
        }).ConfigureAwait(true);
        if (file?.TryGetLocalPath() is not { Length: > 0 } path)
            return;

        vm.StartRecording(path);
    }

    private void OnStopRecording(object? sender, RoutedEventArgs e) => ViewModel?.StopRecording();

    private async void OnExportText(object? sender, RoutedEventArgs e) =>
        await ExportAsync("serialx-display", "txt", BuildDisplayText).ConfigureAwait(true);

    private static string BuildDisplayText(TimelineViewModel vm)
    {
        var sb = new StringBuilder();
        foreach (FrameRowModel row in vm.Rows)
        {
            sb.Append(row.Index).Append(',').Append(row.TimeText).Append(',')
              .Append(row.SessionId).Append(',').Append(row.Direction).Append(',')
              .Append(row.Preview).AppendLine();
        }

        return sb.ToString();
    }

    private async void OnStartRedirect(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "接收转向文件",
            SuggestedFileName = "serialx-receive.txt",
            FileTypeChoices = [new FilePickerFileType("文本文件") { Patterns = ["*.txt"] }],
        }).ConfigureAwait(true);
        if (file?.TryGetLocalPath() is { Length: > 0 } path)
            vm.StartRedirect(path);
    }

    private async void OnStopRedirect(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            await vm.StopRedirectAsync().ConfigureAwait(true);
    }
}
