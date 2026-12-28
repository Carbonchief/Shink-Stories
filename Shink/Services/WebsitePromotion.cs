using System.Text.Json.Serialization;

namespace Shink.Services;

public enum PromotionStatus { Off, Scheduled, Active, Ended }

public sealed record WebsitePromotion(Guid Id, string ImagePath, string Description, string Link,
    bool Home, bool Luister, bool Winkel, int DisplayLimit, bool Enabled)
{
    public DateTimeOffset? StartsAt { get; init; }
    public DateTimeOffset? EndsAt { get; init; }

    public static WebsitePromotion Empty => new(Guid.Empty, "", "", "", false, true, false, 1, false);

    public bool IsValid() =>
        Id != Guid.Empty && (Home || Luister || Winkel) && DisplayLimit is >= 0 and <= 3 &&
        !string.IsNullOrWhiteSpace(Description) && Description.Length <= 180 &&
        IsDestination(Link) && IsDestination(ImagePath) &&
        ((StartsAt is null && EndsAt is null) || StartsAt < EndsAt);

    public static bool IsDestination(string? value) =>
        value is { Length: > 0 and <= 2048 } &&
        (value.StartsWith('/') || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
        LandingPageContentValidator.IsSafeLinkUrl(value);

    public PromotionStatus StatusAt(DateTimeOffset now)
    {
        if (!Enabled || !IsValid()) return PromotionStatus.Off;
        if (now < StartsAt) return PromotionStatus.Scheduled;
        return now >= EndsAt ? PromotionStatus.Ended : PromotionStatus.Active;
    }

    public bool ShowsOn(string page) => ShowsOn(page, DateTimeOffset.UtcNow);

    public bool ShowsOn(string page, DateTimeOffset now) => StatusAt(now) == PromotionStatus.Active && page switch
    {
        "home" => Home,
        "luister" => Luister,
        "winkel" => Winkel,
        _ => false
    };
}

public sealed record PromotionSettings(
    [property: JsonPropertyName("setting_value")] WebsitePromotion Promotion,
    [property: JsonPropertyName("updated_at")] DateTimeOffset? UpdatedAt);
