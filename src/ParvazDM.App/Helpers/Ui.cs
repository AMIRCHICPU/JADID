using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ParvazDM.Presentation.Theming;

namespace ParvazDM.App.Helpers;

/// <summary>Small functions used from x:Bind so views need no converters.</summary>
public static class Ui
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisibleIfNotNull(object? value) => value is null ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility CollapsedIfNotNull(object? value) => value is null ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisibleIfText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
    public static bool Not(bool value) => !value;

    public static ImageSource? Image(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? new BitmapImage(uri) { DecodePixelWidth = 320 }
            : null;

    public static SolidColorBrush Brush(string hex) =>
        Rgb.TryParse(hex, out var c) ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B)) : new SolidColorBrush(Colors.Transparent);

    public static FlowDirection Direction(bool rtl) => rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static FontFamily Font(string name) => new(name);
}
