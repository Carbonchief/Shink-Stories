using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shink.Services;

public sealed partial class SupabaseSubscriptionLedgerService
{
    private async Task<bool> HasUnverifiedPayFastRenewalAsync(
        SelfServiceSubscriptionContext context, IReadOnlyList<SelfServiceSubscriptionRow> subscriptions,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        // The candidate view considers notifications up to three days before renewal.
        // A COMPLETE notification pending verification must not lead to a second checkout.
        var ids = subscriptions.Where(row =>
                string.Equals(row.Provider, "payfast", StringComparison.OrdinalIgnoreCase)
                && row.CancelledAt is null && row.NextRenewalAt <= nowUtc.AddDays(3))
            .Select(row => Uri.EscapeDataString(row.SubscriptionId!)).ToArray();
        if (ids.Length == 0) return false;

        try
        {
            var uri = new Uri(context.BaseUri,
                $"rest/v1/payfast_renewal_candidates?select=subscription_id&subscription_id=in.({string.Join(',', ids)})&limit=1");
            using var request = CreateRequest(HttpMethod.Get, uri, context.ApiKey);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var rows = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 0;
        }
        catch (Exception ex) when (IsCheckoutLookupFailure(ex, cancellationToken))
        {
            _logger.LogWarning("Could not check for an outstanding PayFast renewal before checkout.");
            return true;
        }
    }

    public async Task ReconcilePayFastRenewalsAsync(CancellationToken cancellationToken = default)
    {
        var apiKey = ResolveApiKey();
        if (!TryBuildSupabaseBaseUri(out var baseUri) || string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        var uri = new Uri(baseUri, "rest/v1/payfast_renewal_candidates?order=received_at.desc&limit=50");
        using var request = CreateRequest(HttpMethod.Get, uri, apiKey);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var candidates = await response.Content.ReadFromJsonAsync<PayFastRenewalCandidate[]>(cancellationToken);
        foreach (var row in (candidates ?? []).DistinctBy(c => c.TransactionId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var runDate = await _payFastCheckoutService.VerifyMonthlyRenewalAsync(
                    row.TransactionId, row.PaymentId, row.Token, row.AmountZar, cancellationToken);
                if (runDate is null)
                {
                    _logger.LogWarning("PayFast renewal requires review. failure_id={FailureId}", row.FailureId);
                    continue;
                }

                using var apply = CreateJsonRequest(HttpMethod.Post,
                    new Uri(baseUri, "rest/v1/rpc/apply_verified_payfast_renewal"), apiKey, new
                    {
                        p_failure_id = row.FailureId,
                        p_subscription_id = row.SubscriptionId,
                        p_payment_id = row.PaymentId,
                        p_transaction_id = row.TransactionId,
                        p_token = row.Token,
                        p_amount = row.AmountZar,
                        p_run_date = runDate
                    }, "return=representation");
                using var applied = await _httpClient.SendAsync(apply, cancellationToken);
                applied.EnsureSuccessStatusCode();
                if (await applied.Content.ReadFromJsonAsync<bool>(cancellationToken))
                {
                    _logger.LogInformation("Reconciled PayFast renewal. failure_id={FailureId}", row.FailureId);
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // The merchant settings apply to the entire batch. Leave every outstanding
                // notification available to the next scheduled check.
                _logger.LogError("PayFast rejected merchant authentication (HTTP {Status}). Stopping this renewal check.",
                    (int)ex.StatusCode.Value);
                return;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                // Do not log exceptions containing provider URLs or payment details.
                _logger.LogWarning("PayFast renewal check will retry. failure_id={FailureId} error={Error}",
                    row.FailureId, ex.GetType().Name);
            }
        }
    }

    private sealed record PayFastRenewalCandidate(
        [property: JsonPropertyName("failure_id")] Guid FailureId,
        [property: JsonPropertyName("subscription_id")] Guid SubscriptionId,
        [property: JsonPropertyName("provider_payment_id")] string PaymentId,
        [property: JsonPropertyName("provider_transaction_id")] string TransactionId,
        [property: JsonPropertyName("provider_token")] string Token,
        [property: JsonPropertyName("billing_amount_zar")] decimal AmountZar);
}
