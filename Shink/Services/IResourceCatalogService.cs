using Shink.Components.Content;

namespace Shink.Services;

public interface IResourceCatalogService
{
    Task<IReadOnlyList<ResourceTypeCatalog>> GetResourceTypesAsync(CancellationToken cancellationToken = default);

    Task<ResourceDocumentDownload?> GetDocumentDownloadAsync(
        Guid resourceDocumentId,
        CancellationToken cancellationToken = default);

    Task<ResourceDocumentPreviewDownload?> GetDocumentPreviewAsync(
        Guid resourceDocumentId,
        CancellationToken cancellationToken = default);
}

public sealed record ResourceTypeCatalog(
    Guid ResourceTypeId,
    string Slug,
    string Name,
    string? Description,
    int SortOrder,
    IReadOnlyList<ResourceDocumentItem> Documents);

public sealed record ResourceDocumentItem(
    Guid ResourceDocumentId,
    string FileName,
    string Title,
    string Url,
    string? PreviewUrl,
    string? RequiredTierCode,
    long SizeBytes,
    DateTimeOffset LastModified)
{
    public string FormatFileSize()
    {
        var units = new[] { "B", "KB", "MB", "GB" };
        var size = Convert.ToDouble(SizeBytes);
        var unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{SizeBytes} {units[unitIndex]}"
            : $"{size:0.#} {units[unitIndex]}";
    }

    public bool IsAvailableFor(IEnumerable<string> activeTierCodes) =>
        string.IsNullOrWhiteSpace(RequiredTierCode) ||
        (StoryAccessPolicy.GrantsAllStoriesAccess(RequiredTierCode)
            ? StoryAccessPolicy.HasAllStoriesAccess(activeTierCodes)
            : activeTierCodes.Contains(RequiredTierCode.Trim(), StringComparer.OrdinalIgnoreCase));
}

public sealed record ResourceDocumentDownload(
    Guid ResourceDocumentId,
    string DownloadFileName,
    string ContentType,
    string StorageBucket,
    string StorageObjectKey,
    string? RequiredTierCode,
    DateTimeOffset? LastModified);

public sealed record ResourceDocumentPreviewDownload(
    Guid ResourceDocumentId,
    string ContentType,
    string StorageBucket,
    string StorageObjectKey,
    string? RequiredTierCode,
    DateTimeOffset? LastModified);
