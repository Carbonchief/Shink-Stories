using Shink.Mobile.Services;

namespace Shink.Mobile.Pages;

internal sealed class StoryCover : Border
{
    private readonly Grid _layers = new();

    public StoryCover(MobileApiClient api, double cornerRadius = 16)
    {
        Artwork = new ProgressiveCachedImage(api)
        {
            PrepareForScrolling = true,
            Aspect = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        _layers.Add(Artwork);
        Content = _layers;
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = cornerRadius };
    }

    public ProgressiveCachedImage Artwork { get; }

    public void AddOverlay(View overlay) => _layers.Add(overlay);

    public static double HeightForWidth(double width) => width * 4d / 3d;
}
