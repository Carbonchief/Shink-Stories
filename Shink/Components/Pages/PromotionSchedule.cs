using System.Globalization;

namespace Shink.Components.Pages;

internal static class PromotionSchedule
{
    private const string InputFormat = "yyyy-MM-dd'T'HH:mm";

    public static string Format(DateTimeOffset? instant) =>
        instant?.ToOffset(AdminNotificationSchedule.SouthAfricaOffset)
            .ToString(InputFormat, CultureInfo.InvariantCulture) ?? "";

    public static DateTimeOffset? Parse(string? input)
    {
        if (!DateTime.TryParseExact(input, [InputFormat, InputFormat + ":ss"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) || local.Year < 2)
            return null;
        return new DateTimeOffset(local, AdminNotificationSchedule.SouthAfricaOffset).ToUniversalTime();
    }
}
