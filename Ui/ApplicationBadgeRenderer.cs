using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EventGhostDotNet.PluginContracts;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Size = System.Windows.Size;

namespace EventGhostDotNet.Ui;

internal static class ApplicationBadgeRenderer
{
    private const int Size = 32;

    public static ImageSource CreateOverlay(ApplicationBadge badge)
    {
        var (red, green, blue) = ApplicationBadgeColors.GetRgb(badge.Color);
        var panel = new Grid
        {
            Width = Size,
            Height = Size,
            Children =
            {
                new Border
                {
                    Width = Size,
                    Height = Size,
                    CornerRadius = new CornerRadius(Size / 2d),
                    Background = new SolidColorBrush(Color.FromRgb(red, green, blue)),
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(1.5),
                    Child = badge.Count is { } count
                        ? new TextBlock
                        {
                            Text = count > 99 ? "99+" : count.ToString(),
                            Foreground = Brushes.White,
                            FontFamily = new FontFamily("Segoe UI"),
                            FontSize = count > 9 ? 12 : 16,
                            FontWeight = FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, -1, 0, 0)
                        }
                        : null
                }
            }
        };
        panel.Measure(new Size(Size, Size));
        panel.Arrange(new Rect(0, 0, Size, Size));
        panel.UpdateLayout();

        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        bitmap.Freeze();
        return bitmap;
    }
}
