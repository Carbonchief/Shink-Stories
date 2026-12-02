using System.Text.Json.Serialization;

namespace Shink.Components.Content;

public sealed record LuisterFeaturedImage(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("afterPlaylistId")] Guid AfterPlaylistId,
    [property: JsonPropertyName("imagePath")] string ImagePath,
    [property: JsonPropertyName("altText")] string AltText,
    [property: JsonPropertyName("linkUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LinkUrl = null);
