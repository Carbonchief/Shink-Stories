using AVKit;
using Microsoft.Maui.Handlers;
using Shink.Mobile.Views;
using UIKit;

namespace Shink.Mobile.Platforms.iOS;

public sealed class CastRoutePickerViewHandler : ViewHandler<CastRoutePickerView, AVRoutePickerView>
{
    public static readonly IPropertyMapper<CastRoutePickerView, CastRoutePickerViewHandler> Mapper =
        new PropertyMapper<CastRoutePickerView, CastRoutePickerViewHandler>(ViewMapper);

    public CastRoutePickerViewHandler()
        : base(Mapper)
    {
    }

    protected override AVRoutePickerView CreatePlatformView()
    {
        return new AVRoutePickerView
        {
            ActiveTintColor = UIColor.FromRGB(244, 162, 97),
            BackgroundColor = UIColor.Clear,
            TintColor = UIColor.FromRGB(28, 28, 28)
        };
    }
}
