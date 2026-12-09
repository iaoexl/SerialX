using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ScottPlot;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class FrameStatsPanel : UserControl
{
    private TimelineViewModel? _timeline;

    public FrameStatsPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is FrameStatsViewModel vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(FrameStatsViewModel.LengthBuckets)
                        or nameof(FrameStatsViewModel.DeltaBuckets))
                    {
                        Redraw(vm);
                    }
                };
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (DataContext is not FrameStatsViewModel vm)
            return;

        var window = this.FindAncestorOfType<Window>();
        if (window?.DataContext is not MainWindowViewModel main)
            return;

        _timeline = main.Timeline;
        _timeline.Rows.CollectionChanged += (_, _) => vm.Append(_timeline.Rows.ToArray());
        vm.Append(_timeline.Rows.ToArray());
    }

    private void Redraw(FrameStatsViewModel vm)
    {
        DrawHistogram(LengthPlot.Plot, vm.LengthBuckets, "Frame length (bytes)");
        DrawHistogram(DeltaPlot.Plot, vm.DeltaBuckets, "Delta (ms)");
        LengthPlot.Refresh();
        DeltaPlot.Refresh();
    }

    private static void DrawHistogram(Plot plot, IReadOnlyList<HistogramBucket> buckets, string title)
    {
        plot.Clear();
        if (buckets.Count == 0 || buckets.All(b => b.Count == 0))
        {
            plot.Title($"{title} - no data");
            plot.Axes.AutoScale();
            return;
        }

        double[] positions = new double[buckets.Count];
        double[] values = new double[buckets.Count];
        for (int i = 0; i < buckets.Count; i++)
        {
            positions[i] = buckets[i].LowerBound;
            values[i] = buckets[i].Count;
        }

        plot.Add.Bars(positions, values);
        plot.Title(title);
        plot.Axes.AutoScale();
    }
}
