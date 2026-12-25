using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace ParvazDM.App.Controls;

/// <summary>Live speed history as a smooth area chart (newest sample on the right).</summary>
public sealed partial class SpeedChart : Canvas
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(object), typeof(SpeedChart), new PropertyMetadata(null, (d, _) => ((SpeedChart)d).Redraw()));

    public SpeedChart()
    {
        Height = 96;
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
        // The chart is a picture of time, so it never mirrors in the Persian layout.
        FlowDirection = FlowDirection.LeftToRight;
    }

    /// <summary>IReadOnlyList&lt;double&gt; of bytes per second.</summary>
    public object? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private void Redraw()
    {
        Children.Clear();
        double w = ActualWidth, h = ActualHeight > 0 ? ActualHeight : Height;
        if (w <= 0 || h <= 0) return;

        for (int i = 1; i < 4; i++)
        {
            var grid = new Line { X1 = 0, X2 = w, Y1 = h * i / 4, Y2 = h * i / 4, Stroke = Res("PdmStrokeBrush"), StrokeThickness = 1 };
            Children.Add(grid);
        }

        if (Samples is not IReadOnlyList<double> samples || samples.Count < 2) return;
        double max = Math.Max(1, samples.Max()) * 1.15;
        int capacity = ViewModelsLength;
        double step = w / (capacity - 1);
        double xStart = w - step * (samples.Count - 1);

        var line = new PointCollection();
        var area = new PointCollection { new Point(xStart, h) };
        for (int i = 0; i < samples.Count; i++)
        {
            var p = new Point(xStart + i * step, h - samples[i] / max * (h - 4));
            line.Add(p);
            area.Add(p);
        }
        area.Add(new Point(w, h));

        var fill = Res("PdmAccentBrush");
        Children.Add(new Polygon { Points = area, Fill = fill, Opacity = 0.18 });
        Children.Add(new Polyline { Points = line, Stroke = fill, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
    }

    private static int ViewModelsLength => Presentation.ViewModels.DownloadItemViewModel.SpeedHistoryLength;
}
