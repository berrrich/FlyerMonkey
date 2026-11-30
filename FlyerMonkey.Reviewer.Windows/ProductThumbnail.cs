using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace FlyerMonkey.Reviewer.Windows;

/// <summary>Uses the card width, capped at one physical display pixel per source pixel.</summary>
public sealed class ProductThumbnail : Image
{
    public static readonly DependencyProperty ImagePathProperty = DependencyProperty.Register(
        nameof(ImagePath), typeof(string), typeof(ProductThumbnail), new PropertyMetadata(null, (target, _) =>
            ((ProductThumbnail)target).Reload()));
    private static readonly DependencyPropertyKey MissingVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(MissingVisibility), typeof(Visibility), typeof(ProductThumbnail), new PropertyMetadata(Visibility.Collapsed));
    public static readonly DependencyProperty MissingVisibilityProperty = MissingVisibilityPropertyKey.DependencyProperty;

    private static readonly Lazy<BitmapImage> Placeholder = new(() =>
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/FlyerMonkey.Reviewer.Windows;component/Assets/Images/product-placeholder.png"));
        image.Freeze();
        return image;
    });

    public string? ImagePath { get => (string?)GetValue(ImagePathProperty); set => SetValue(ImagePathProperty, value); }
    public Visibility MissingVisibility => (Visibility)GetValue(MissingVisibilityProperty);

    public void Reload()
    {
        Source = null;
        SetValue(MissingVisibilityPropertyKey, Visibility.Collapsed);
        if (string.IsNullOrWhiteSpace(ImagePath))
            return;
        try
        {
            using var stream = File.OpenRead(ImagePath);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            Source = image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
            or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            Source = Placeholder.Value;
            SetValue(MissingVisibilityPropertyKey, Visibility.Visible);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Source is BitmapSource bitmap)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            availableSize.Width = Math.Min(availableSize.Width, bitmap.PixelWidth / dpi.DpiScaleX);
            availableSize.Height = Math.Min(availableSize.Height, bitmap.PixelHeight / dpi.DpiScaleY);
        }
        return base.MeasureOverride(availableSize);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateMeasure();
    }
}
