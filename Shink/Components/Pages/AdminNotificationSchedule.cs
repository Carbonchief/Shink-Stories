using System.Globalization;

namespace Shink.Components.Pages;

public sealed class AdminNotificationSchedule
{
    public static readonly TimeSpan SouthAfricaOffset = TimeSpan.FromHours(2);
    public bool IsEditing { get; private init; }
    public bool Later { get; set; }
    public string? LocalTime { get; set; }

    public static AdminNotificationSchedule ForEdit(DateTimeOffset scheduledFor) => new()
    {
        IsEditing = true,
        Later = true,
        LocalTime = scheduledFor.ToOffset(SouthAfricaOffset).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)
    };

    public bool TryGetScheduledFor(out DateTimeOffset? scheduledFor)
    {
        scheduledFor = null;
        if (!Later) return !IsEditing;
        if (!DateTime.TryParseExact(LocalTime, ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) || time.Year < DateTime.UtcNow.Year)
            return false;
        scheduledFor = new DateTimeOffset(time, SouthAfricaOffset);
        return scheduledFor > DateTimeOffset.UtcNow;
    }
}
