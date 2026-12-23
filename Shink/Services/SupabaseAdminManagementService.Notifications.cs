namespace Shink.Services;

public sealed partial class SupabaseAdminManagementService
{
    public async Task<IReadOnlyList<AdminNotificationTarget>> GetManualNotificationTargetsAsync(string? adminEmail,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();

        Task<IReadOnlyList<T>> LoadAsync<T>(string query) => FetchRowsPagedAsync<T>(
            new Uri(context.BaseUri, "rest/v1/" + query), context.ApiKey, int.MaxValue, cancellationToken, throwOnFailure: true);

        // Fetch only the fields needed by the picker. The queue RPC rechecks manual_notification_target at submission.
        var stories = LoadAsync<StoryRow>("stories?select=story_id,title,slug,thumbnail_image_path,cover_image_path," +
            "story_type,audio_object_key,video_object_key,published_at&status=eq.published&order=story_id.asc");
        var playlists = LoadAsync<PlaylistRow>("story_playlists?select=playlist_id,title,slug,system_key,showcase_image_path," +
            "logo_image_path,backdrop_image_path&is_enabled=eq.true&order=playlist_id.asc");
        var items = LoadAsync<PlaylistItemRow>("story_playlist_items?select=playlist_id,story_id&order=playlist_id.asc,story_id.asc");
        var products = LoadAsync<StoreProductRow>("store_products?select=store_product_id,name,slug,image_path&is_enabled=eq.true&order=store_product_id.asc");
        await Task.WhenAll(stories, playlists, items, products);

        var targets = new List<AdminNotificationTarget>();
        var now = DateTimeOffset.UtcNow;
        var published = new HashSet<Guid>();
        foreach (var story in await stories)
        {
            if (story.PublishedAt > now || string.IsNullOrWhiteSpace(story.StoryType == "video" ? story.VideoObjectKey : story.AudioObjectKey))
                continue;
            published.Add(story.StoryId);
            Add(AdminNotificationKind.Story, story.StoryId, story.Title, story.Slug, story.ThumbnailImagePath, story.CoverImagePath);
        }

        var playable = (await items).Where(i => published.Contains(i.StoryId)).Select(i => i.PlaylistId).ToHashSet();
        foreach (var playlist in await playlists)
        {
            if (playlist.SystemKey is "speellyste" or "my-stories" or "favourites" ||
                !(playable.Contains(playlist.PlaylistId) || (playlist.Slug == "all-stories" && published.Count > 0)))
                continue;
            Add(AdminNotificationKind.Playlist, playlist.PlaylistId, playlist.Title, playlist.Slug,
                playlist.ShowcaseImagePath, playlist.LogoImagePath, playlist.BackdropImagePath);
        }
        foreach (var product in await products)
            Add(AdminNotificationKind.Product, product.StoreProductId, product.Name, product.Slug, product.ImagePath);

        return targets.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Slug).ToArray();

        void Add(AdminNotificationKind kind, Guid id, string? title, string? slug, params string?[] images)
        {
            if (id == Guid.Empty || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(slug)) return;
            var image = images.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))?.Trim();
            targets.Add(new(kind, id, title.Trim(), slug.Trim(), image?.StartsWith("~/", StringComparison.Ordinal) == true ? image[1..] : image));
        }
    }

    public async Task<AdminNotificationTestResult> SendTestNotificationAsync(string? adminEmail, AdminNotificationTestRequest request,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        if (request.RequestId == Guid.Empty || !Enum.IsDefined(request.Kind) || request.ItemId == Guid.Empty ||
            (request.ItemId is null && request.Kind != AdminNotificationKind.Product) ||
            string.IsNullOrWhiteSpace(request.ItemTitle) || !AdminNotificationRequest.IsValidText(request.Title, request.Message))
            return new(false);

        // The signed-in admin is the only recipient. A test never enters the broadcast queue.
        return await InvokeRpcAsync<AdminNotificationTestResult>(context.BaseUri, context.ApiKey, "send_admin_notification_test", new
        {
            p_admin_email = context.AdminEmail,
            p_request_id = request.RequestId,
            p_kind = request.Kind.ToString().ToLowerInvariant(),
            p_item_id = request.ItemId,
            p_item_title = request.ItemTitle.Trim(),
            p_title = request.Title.Trim(),
            p_message = request.Message.Trim()
        }, cancellationToken, throwOnFailure: true) ?? throw new InvalidOperationException("Missing notification test result.");
    }

    public async Task<bool> QueueManualNotificationAsync(string? adminEmail, AdminNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        if (request.RequestId == Guid.Empty || request.ItemId == Guid.Empty || !Enum.IsDefined(request.Kind) ||
            string.IsNullOrWhiteSpace(request.ItemTitle) || !AdminNotificationRequest.IsValidText(request.Title, request.Message) ||
            request.ScheduledFor <= DateTimeOffset.UtcNow)
            return false;

        return await InvokeRpcAsync<bool>(context.BaseUri, context.ApiKey, "queue_manual_notification", new
        {
            p_request_id = request.RequestId,
            p_kind = request.Kind.ToString().ToLowerInvariant(),
            p_item_id = request.ItemId,
            p_item_title = request.ItemTitle.Trim(),
            p_title = request.Title.Trim(),
            p_message = request.Message.Trim(),
            p_scheduled_for = request.ScheduledFor?.ToUniversalTime()
        }, cancellationToken, throwOnFailure: true);
    }

    public async Task<IReadOnlyList<AdminNotificationEntry>> GetManualNotificationsAsync(string? adminEmail,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        var since = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-7).ToString("O"));
        var uri = new Uri(context.BaseUri, "rest/v1/admin_manual_notifications?select=request_id,revision,kind,item_id,item_title,title,message,created_at,scheduled_for,state,image_path" +
            $"&or=(state.eq.pending,and(state.in.(skipped,queued),scheduled_for.gte.{since}))&order=scheduled_for.asc,request_id.asc");
        return await FetchRowsAsync<AdminNotificationEntry>(uri, context.ApiKey, cancellationToken, throwOnFailure: true);
    }

    public async Task<bool> EditManualNotificationAsync(string? adminEmail, AdminNotificationEdit edit,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        if (edit.RequestId == Guid.Empty || edit.Revision < 1 || edit.ScheduledFor <= DateTimeOffset.UtcNow ||
            !AdminNotificationRequest.IsValidText(edit.Title, edit.Message))
            return false;

        return await InvokeRpcAsync<bool>(context.BaseUri, context.ApiKey, "edit_manual_notification", new
        {
            p_request_id = edit.RequestId,
            p_revision = edit.Revision,
            p_title = edit.Title.Trim(),
            p_message = edit.Message.Trim(),
            p_scheduled_for = edit.ScheduledFor.ToUniversalTime()
        }, cancellationToken, throwOnFailure: true);
    }

    public async Task<bool> DeleteManualNotificationAsync(string? adminEmail, Guid requestId, int revision,
        CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        if (requestId == Guid.Empty || revision < 1) return false;
        return await InvokeRpcAsync<bool>(context.BaseUri, context.ApiKey, "delete_manual_notification",
            new { p_request_id = requestId, p_revision = revision }, cancellationToken, throwOnFailure: true);
    }
}
