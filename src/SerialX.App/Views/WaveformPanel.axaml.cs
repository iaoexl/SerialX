using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ScottPlot;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class WaveformPanel : UserControl
{
    private WaveformViewModel? _observed;
    private MainWindowViewModel? _main;
    private NotifyCollectionChangedEventHandler? _rowsHandler;
    private bool _attached;

    public WaveformPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (ReferenceEquals(DataContext, _observed))
                return;

            if (_observed is not null)
                _observed.PropertyChanged -= OnViewModelPropertyChanged;

            _observed = DataContext as WaveformViewModel;
            if (_observed is not null)
                _observed.PropertyChanged += OnViewModelPropertyChanged;

            HookTimeline();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        HookTimeline();
        if (_observed is not null && _main is not null)
            _observed.AppendNewRows(_main.Timeline.Rows.ToArray());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        UnhookTimeline();
        base.OnDetachedFromVisualTree(e);
    }

    private void UnhookTimeline()
    {
        if (_main is not null && _rowsHandler is not null)
            _main.Timeline.Rows.CollectionChanged -= _rowsHandler;
        _rowsHandler = null;
        _main = null;
    }

    private void HookTimeline()
    {
        UnhookTimeline();
        WaveformViewModel? observed = _observed;
        if (observed is null || !_attached)
            return;

        if (this.FindAncestorOfType<Window>()?.DataContext is not MainWindowViewModel main)
            return;


        _rowsHandler = (_, _) =>
        {
            if (main.Timeline.Rows.Count == 0)
                observed.ClearCommand.Execute(null);
            else
                observed.AppendNewRows(main.Timeline.Rows.ToArray());
        };
        main.Timeline.Rows.CollectionChanged += _rowsHandler;
        _main = main;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WaveformViewModel.RenderChannels) && _observed is not null)
            Redraw(_observed);
    }

    private void Redraw(WaveformViewModel vm)
    {
        Plot plot = WavePlot.Plot;
        plot.Clear();

        ScottPlot.Color[] palette =
        [
            ScottPlot.Colors.Blue,
            ScottPlot.Colors.Red,
            ScottPlot.Colors.Green,
            ScottPlot.Colors.Orange,
        ];

        for (int i = 0; i < vm.RenderChannels.Count; i++)
        {
            WaveformChannel channel = vm.RenderChannels[i];
            if (channel.Series.Xs.Length == 0)
                continue;

            var scatter = plot.Add.Scatter(channel.Series.Xs, channel.Series.Ys);
            scatter.LegendText = WaveformViewModel.BuildLegendText(channel.SessionId);
            scatter.Color = palette[i % palette.Length];
        }

        plot.Title(WaveformViewModel.PlotTitle);
        plot.Axes.AutoScale();
        plot.Legend.IsVisible = vm.RenderChannels.Count > 0;
        WavePlot.Refresh();
    }
}
