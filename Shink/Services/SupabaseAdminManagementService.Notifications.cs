namespace Shink.Services;

public sealed partial class SupabaseAdminManagementService
{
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
        var uri = new Uri(context.BaseUri, "rest/v1/admin_manual_notifications?select=request_id,revision,kind,item_id,item_title,title,message,scheduled_for,state,image_path" +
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
