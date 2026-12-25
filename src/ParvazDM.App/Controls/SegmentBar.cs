using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ParvazDM.Core.Models;

namespace ParvazDM.App.Controls;

/// <summary>Draws each segment of a download at its position in the file, filled by how much of it is done.</summary>
public sealed partial class SegmentBar : Canvas
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(object), typeof(SegmentBar), new PropertyMetadata(null, (d, _) => ((SegmentBar)d).Redraw()));

    public static readonly DependencyProperty TotalBytesProperty = DependencyProperty.Register(
        nameof(TotalBytes), typeof(double), typeof(SegmentBar), new PropertyMetadata(0d, (d, _) => ((SegmentBar)d).Redraw()));

    public static readonly DependencyProperty FallbackFractionProperty = DependencyProperty.Register(
        nameof(FallbackFraction), typeof(double), typeof(SegmentBar), new PropertyMetadata(0d, (d, _) => ((SegmentBar)d).Redraw()));

    public SegmentBar()
    {
        Height = 14;
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
    }

    /// <summary>IReadOnlyList&lt;SegmentSnapshot&gt;.</summary>
    public object? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public double TotalBytes
    {
        get => (double)GetValue(TotalBytesProperty);
        set => SetValue(TotalBytesProperty, value);
    }

    /// <summary>Progress 0..1 drawn as one bar when there are no segments (single connection, media, finished).</summary>
    public double FallbackFraction
    {
        get => (double)GetValue(FallbackFractionProperty);
        set => SetValue(FallbackFractionProperty, value);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private void Redraw()
    {
        Children.Clear();
        double width = ActualWidth, height = ActualHeight > 0 ? ActualHeight : Height;
        if (width <= 0) return;

        Children.Add(new Rectangle { Width = width, Height = height, RadiusX = 4, RadiusY = 4, Fill = Res("PdmSurfaceHoverBrush") });

        var segments = Segments as IReadOnlyList<SegmentSnapshot>;
        double total = TotalBytes;
        // In the Persian layout the canvas is mirrored by FlowDirection, so the file fills from the right.
        if (segments is null || segments.Count == 0 || total <= 0)
        {
            double w = Math.Clamp(FallbackFraction, 0, 1) * width;
            if (w > 0) Children.Add(new Rectangle { Width = w, Height = height, RadiusX = 4, RadiusY = 4, Fill = Res("PdmAccentBrush") });
            return;
        }

        foreach (var s in segments)
        {
            if (s.End < 0) continue;
            double x = s.Start / total * width;
            double segWidth = Math.Max(1, (s.End - s.Start + 1) / total * width);
            double done = Math.Min(segWidth, s.Committed / total * width);

            // Thin divider at the start of each segment shows where connections split the file.
            var divider = new Rectangle { Width = 1, Height = height, Fill = Res("PdmStrokeBrush") };
            SetLeft(divider, x);
            Children.Add(divider);

            if (done > 0.5)
            {
                var fill = new Rectangle { Width = done, Height = height - 4, RadiusX = 2, RadiusY = 2, Fill = Res("PdmAccentBrush") };
                SetLeft(fill, x);
                SetTop(fill, 2);
                Children.Add(fill);
            }
        }
    }
}
