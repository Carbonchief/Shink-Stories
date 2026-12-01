using System.Security.Claims;

namespace Shink.Services;

// Identity is resolved from the authenticated server session, never from a form.
public interface ISubscriberPlaylistService
{
    Task<SubscriberPlaylistListResult> GetPlaylistsAsync(Guid? playlistId = null, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null);
    Task<SubscriberPlaylistSaveResult> SavePlaylistAsync(Guid? playlistId, string title, IReadOnlyList<string> storySlugs, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null, string? expectedRevision = null);
    Task<SubscriberPlaylistAppendResult> AppendStoryAsync(Guid playlistId, string storySlug, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null);
    Task<bool> DeletePlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null);
}

public sealed record SubscriberPlaylist(Guid PlaylistId, string Title, IReadOnlyList<string> StorySlugs, string? Revision = null);
public sealed record SubscriberPlaylistListResult(bool IsSuccess, IReadOnlyList<SubscriberPlaylist> Playlists, string? ErrorMessage = null);
public sealed record SubscriberPlaylistSaveResult(bool IsSuccess, SubscriberPlaylist? Playlist = null, string? ErrorMessage = null);
public sealed record SubscriberPlaylistAppendResult(bool IsSuccess, string? Title = null, bool AlreadyAdded = false, string? ErrorMessage = null);
