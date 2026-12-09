using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SerialX.App.Models;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class TimelineView : UserControl
{
    public TimelineView()
    {
        InitializeComponent();
    }

    private TimelineViewModel? ViewModel => DataContext as TimelineViewModel;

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
        await ExportAsync("导出时间轴日志", "serialx-log.csv", "*.csv", vm => vm.BuildCsv()).ConfigureAwait(true);

    private async void OnExportHex(object? sender, RoutedEventArgs e) =>
        await ExportAsync("导出数据帧 HEX", "serialx-frames.txt", "*.txt", vm => vm.BuildHexDump()).ConfigureAwait(true);

    private async Task ExportAsync(
        string title,
        string suggestedFileName,
        string pattern,
        Func<TimelineViewModel, string> buildText)
    {
        TimelineViewModel? vm = (DataContext as TimelineViewModel);
        if (vm is null)
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { } storage)
            return;

        var options = new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices =
            [
                new FilePickerFileType("文本文件") { Patterns = [pattern] },
            ],
        };

        IStorageFile? file = await storage.SaveFilePickerAsync(options).ConfigureAwait(true);
        if (file is null)
            return;

        await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(true);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(buildText(vm)).ConfigureAwait(true);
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

    private async void OnExportText(object? sender, RoutedEventArgs e)
    {
        TimelineViewModel? vm = ViewModel;
        if (vm is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "另存显示内容",
            SuggestedFileName = "serialx-display.txt",
            FileTypeChoices = [new FilePickerFileType("文本文件") { Patterns = ["*.txt"] }],
        }).ConfigureAwait(true);
        if (file is null)
            return;

        await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(true);
        await using var writer = new StreamWriter(stream);
        foreach (FrameRowModel row in vm.Rows)
            await writer.WriteLineAsync($"{row.Index},{row.TimeText},{row.SessionId},{row.Direction},{row.Preview}").ConfigureAwait(true);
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
