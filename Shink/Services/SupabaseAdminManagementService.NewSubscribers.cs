using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shink.Services;

public sealed record AdminNewSubscriber(string Email, DateOnly Day, string Source, string Plan,
    string? Evidence = null, DateOnly? LaterPaidDay = null, bool StartedCheckout = false);

public sealed partial class SupabaseAdminManagementService
{
    private sealed record NewSubscriberReport([property: JsonRequired] AdminNewSubscriber[] Accounts);

    public async Task<IReadOnlyList<AdminNewSubscriber>> GetNewSubscribersAsync(
        string? adminEmail, DateOnly from, DateOnly through, CancellationToken cancellationToken = default)
    {
        if (from > through) throw new ArgumentOutOfRangeException(nameof(through));
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        var report = await InvokeRpcAsync<NewSubscriberReport>(context.BaseUri, context.ApiKey, "admin_new_subscribers",
            new { p_from = from, p_through = through }, cancellationToken, throwOnFailure: true);
        return report?.Accounts ?? throw new JsonException("Missing new subscriber report.");
    }
}
