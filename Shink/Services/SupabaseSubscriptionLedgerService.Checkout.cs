using System.Text.Json;

namespace Shink.Services;

public sealed partial class SupabaseSubscriptionLedgerService
{
    private async Task<CheckoutSubscriptionSnapshot?> ReadSubscriptionCheckoutAsync(
        string? email,
        CancellationToken cancellationToken)
    {
        try
        {
            var context = await TryResolveSelfServiceContextAsync(email, cancellationToken, requireSuccessfulLookup: true);
            if (context is null || context.DisabledAt is not null)
            {
                return new CheckoutSubscriptionSnapshot(context, []);
            }

            const int limit = 100;
            var uri = new Uri(context.BaseUri,
                "rest/v1/subscriptions?select=subscription_id,tier_code,provider,source_system,provider_payment_id,provider_transaction_id,provider_token,billing_amount_zar,next_renewal_at,cancelled_at,status,recurring_billing_mode" +
                $"&subscriber_id=eq.{Uri.EscapeDataString(context.SubscriberId)}&tier_code=neq.gratis" +
                $"&or=(status.eq.active,provider.eq.paystack)&order=subscribed_at.desc&limit={limit}");
            using var request = CreateRequest(HttpMethod.Get, uri, context.ApiKey);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var rows = await JsonSerializer.DeserializeAsync<List<SelfServiceSubscriptionRow>>(stream, cancellationToken: cancellationToken);
            if (rows is null || rows.Count >= limit || rows.Any(row => row is null ||
                    string.IsNullOrWhiteSpace(row.SubscriptionId) || string.IsNullOrWhiteSpace(row.Provider) ||
                    string.IsNullOrWhiteSpace(row.TierCode) || string.IsNullOrWhiteSpace(row.Status)))
            {
                throw new JsonException("Incomplete subscription history for checkout.");
            }

            return new CheckoutSubscriptionSnapshot(
                context, rows.Where(row => !string.Equals(row.TierCode, GratisTierCode, StringComparison.OrdinalIgnoreCase)).ToArray());
        }
        catch (Exception exception) when (IsCheckoutLookupFailure(exception, cancellationToken))
        {
            _logger.LogWarning(exception, "Could not read subscription billing history before checkout.");
            return null;
        }
    }

    private async Task<SubscriptionCheckoutAssessment?> GetPaystackCheckoutBlockAsync(
        SelfServiceSubscriptionContext context,
        string email,
        IReadOnlyList<SelfServiceSubscriptionRow> subscriptions,
        string? planChangeSubscriptionCode,
        DateTimeOffset nowUtc,
        PaystackSubscriptionLookupResult? expectedRecovery,
        CancellationToken cancellationToken)
    {
        var uncertain = new SubscriptionCheckoutAssessment(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, "paystack");
        var checkedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var renewingAgreements = 0;
        SubscriptionCheckoutAssessment? recovery = null;
        var hasStoppedAgreement = false;
        try
        {
            foreach (var row in subscriptions.Where(row => string.Equals(row.Provider, "paystack", StringComparison.OrdinalIgnoreCase)))
            {
                // These payments are scheduled by Schink, so there is no Paystack agreement to look up.
                if (string.Equals(row.RecurringBillingMode, SubscriptionRecurringBillingModes.PaystackAuthorizationSchedule, StringComparison.Ordinal))
                {
                    if (IsCurrentlyBillableSelfServiceSubscription(row, nowUtc))
                    {
                        return uncertain;
                    }

                    continue;
                }

                var code = PaystackSubscriptionCodeResolver.ResolveSubscriptionCode(
                    row.Provider, row.SourceSystem, row.ProviderPaymentId, row.ProviderTransactionId);
                if (code is null)
                {
                    if (row.SourceSystem is "admin_override" or "discount_code" ||
                        await IsRetiredPaystackDuplicateAsync(context, row, subscriptions, nowUtc, cancellationToken))
                    {
                        continue;
                    }

                    return uncertain;
                }

                if (!checkedCodes.Add(code))
                {
                    // Imported and native rows can share a provider agreement but have
                    // separate local payment reservations. Check each row's own history.
                    var prior = await GetActivePaymentRecoveryAsync(context.BaseUri, context.ApiKey, row.SubscriptionId,
                        cancellationToken, requireSuccess: true, includeSuspended: true);
                    if (prior is not null && HasSubmittedRetry(prior)) return uncertain;
                    continue;
                }

                // Local failure and cancellation can both leave an agreement open at Paystack.
                var live = await _paystackCheckoutService.GetSubscriptionAsync(code, cancellationToken);
                if (!live.IsSuccess || !string.Equals(live.SubscriptionCode, code, StringComparison.OrdinalIgnoreCase))
                {
                    return uncertain;
                }

                if (IsNonRenewingPaystackStatus(live.Status))
                {
                    // Stopping future renewals does not settle a charge already sent to Paystack.
                    var prior = await GetActivePaymentRecoveryAsync(context.BaseUri, context.ApiKey, row.SubscriptionId,
                        cancellationToken, requireSuccess: true, includeSuspended: true);
                    if (prior is not null && HasSubmittedRetry(prior)) return uncertain;
                    hasStoppedAgreement = true;
                    continue;
                }

                if (live.Status?.Trim().ToLowerInvariant() is not ("active" or "attention"))
                {
                    return uncertain;
                }

                // Count the current agreement too before offering recovery for another one.
                renewingAgreements++;
                if (renewingAgreements > 1)
                {
                    return uncertain;
                }

                if (row.CancelledAt is null && row.Status is "failed" or "active" && row.ProviderPaymentId == code &&
                    row.BillingAmountZar is > 0 && !subscriptions.Any(other => other.SubscriptionId != row.SubscriptionId && other.Status == "active"))
                {
                    var debt = await GetActivePaymentRecoveryAsync(context.BaseUri, context.ApiKey, row.SubscriptionId,
                        cancellationToken, requireSuccess: true, includeSuspended: true);
                    var awaiting = debt is not null && HasSubmittedRetry(debt);
                    if (debt?.ProviderPaymentId == code &&
                        (row.Status == "active" || debt.Resolution == "suspended" || awaiting || IsCustomerReservedRecovery(debt)) &&
                        (awaiting || live.Status == "attention" && live.NextPaymentDate > nowUtc &&
                            TryGetFailedInvoicePeriod(live, email, row.BillingAmountZar.Value, out var start, out var end) &&
                            debt.FirstFailedAt >= start && debt.FirstFailedAt < end))
                    {
                        if (expectedRecovery is not null &&
                            (live.AuthorizationCode != expectedRecovery.AuthorizationCode || live.NextPaymentDate != expectedRecovery.NextPaymentDate))
                            return uncertain;

                        var canUseSavedCard = await CanOfferSavedCardAsync(debt, live, nowUtc, cancellationToken);
                        recovery = new SubscriptionCheckoutAssessment(SubscriptionCheckoutTransitionKinds.CustomerPaymentRetry, "paystack", row.TierCode)
                        {
                            PaystackRecoverySubscriptionCode = code,
                            CustomerRecovery = new CustomerPaymentRecovery(row.SubscriptionId, debt.RecoveryId, row.BillingAmountZar.Value,
                                debt.AuthorizationRetryReference, awaiting, canUseSavedCard) { CardExpired = live.IsCardExpired(nowUtc) }
                        };
                        continue;
                    }
                }

                if (string.Equals(code, planChangeSubscriptionCode, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // The card-update webhook requires an active, uncancelled row linked by this code.
                if (!string.Equals(row.Status, "active", StringComparison.OrdinalIgnoreCase) ||
                    row.CancelledAt is not null ||
                    !string.Equals(row.ProviderPaymentId, code, StringComparison.OrdinalIgnoreCase))
                {
                    return uncertain;
                }

                recovery = new SubscriptionCheckoutAssessment(
                    SubscriptionCheckoutTransitionKinds.PaystackRecoveryRequired, "paystack", row.TierCode)
                {
                    PaystackRecoverySubscriptionCode = code
                };
            }

            // A promotional pause looks non-renewing at Paystack until Schink resumes it.
            if ((hasStoppedAgreement || planChangeSubscriptionCode is not null || recovery?.CustomerRecovery is not null) &&
                await HasPendingPaystackResumeAsync(context, cancellationToken))
            {
                return uncertain;
            }
        }
        catch (Exception exception) when (IsCheckoutLookupFailure(exception, cancellationToken))
        {
            _logger.LogWarning(exception, "Could not verify an existing Paystack agreement before checkout.");
            return uncertain;
        }

        return recovery;
    }

    private async Task<bool> IsRetiredPaystackDuplicateAsync(
        SelfServiceSubscriptionContext context,
        SelfServiceSubscriptionRow row,
        IReadOnlyList<SelfServiceSubscriptionRow> subscriptions,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        // An old invoice reference can masquerade as a second subscription. Cancellation
        // alone is never proof. The real agreement still goes through the live check above.
        if (row.SourceSystem != "shink_app" || row.Status != "cancelled" || row.TierCode != "story_corner_monthly" ||
            row.RecurringBillingMode != SubscriptionRecurringBillingModes.ProviderSubscription ||
            !(row.CancelledAt <= nowUtc && row.NextRenewalAt <= nowUtc) ||
            string.IsNullOrWhiteSpace(row.ProviderPaymentId) || string.IsNullOrWhiteSpace(row.ProviderTransactionId) ||
            !row.ProviderTransactionId.All(char.IsAsciiDigit))
        {
            return false;
        }

        var agreements = subscriptions.Where(other =>
            other.SubscriptionId != row.SubscriptionId && other.Provider == "paystack" &&
            other.RecurringBillingMode == SubscriptionRecurringBillingModes.ProviderSubscription &&
            PaystackSubscriptionCodeResolver.IsSubscriptionCode(other.ProviderPaymentId)).ToArray();
        if (agreements.Length == 0)
        {
            return false;
        }

        var uri = new Uri(context.BaseUri,
            "rest/v1/subscription_events?select=subscription_id,provider_payment_id,payload" +
            $"&subscription_id=eq.{Uri.EscapeDataString(row.SubscriptionId)}&provider=eq.paystack" +
            "&event_type=eq.paystack.duplicate_retired&processing_status=eq.processed&event_status=eq.confirmed&limit=2");
        using var request = CreateRequest(HttpMethod.Get, uri, context.ApiKey);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var markers = await JsonSerializer.DeserializeAsync<List<JsonElement>>(stream, cancellationToken: cancellationToken);
        if (markers is not [var marker] || TryReadString(marker, "subscription_id") != row.SubscriptionId ||
            TryReadString(marker, "provider_payment_id") != row.ProviderPaymentId)
        {
            return false;
        }

        var id = TryReadNestedString(marker, "payload", "canonical_subscription_id");
        var code = TryReadNestedString(marker, "payload", "canonical_subscription_code");
        return agreements.Any(agreement => agreement.SubscriptionId == id && agreement.ProviderPaymentId == code);
    }

    private async Task<bool> HasPendingPaystackResumeAsync(
        SelfServiceSubscriptionContext context,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(context.BaseUri,
            $"rest/v1/subscription_payment_pauses?select=pause_id&subscriber_id=eq.{Uri.EscapeDataString(context.SubscriberId)}" +
            "&provider=eq.paystack&status=in.(active,resume_pending)&limit=1");
        using var request = CreateRequest(HttpMethod.Get, uri, context.ApiKey);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var pauses = await JsonSerializer.DeserializeAsync<List<JsonElement>>(stream, cancellationToken: cancellationToken);
        return pauses is null || pauses.Count != 0;
    }

    public async Task<SubscriptionCardUpdateLinkResult> CreatePaystackCheckoutRecoveryLinkAsync(
        string? email,
        CancellationToken cancellationToken = default)
    {
        const string errorMessage = "Ons kon nie jou bestaande Paystack-intekening oopmaak nie. Probeer weer of kontak ons vir hulp.";
        var assessment = await AssessSubscriptionCheckoutAsync(email, targetTierCode: null, cancellationToken);
        if (assessment.PaystackRecoverySubscriptionCode is not { } code)
        {
            return new SubscriptionCardUpdateLinkResult(false, ErrorMessage: errorMessage);
        }

        try
        {
            var link = await _paystackCheckoutService.GenerateSubscriptionUpdateLinkAsync(code, cancellationToken);
            if (link.IsSuccess && Uri.TryCreate(link.Link, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && (uri.Host is "paystack.com" or "www.paystack.com") &&
                uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
                uri.AbsolutePath.StartsWith("/manage/subscriptions/", StringComparison.Ordinal))
            {
                return new SubscriptionCardUpdateLinkResult(true, Link: link.Link);
            }
        }
        catch (Exception exception) when (IsCheckoutLookupFailure(exception, cancellationToken))
        {
            _logger.LogWarning(exception, "Could not open the existing Paystack agreement for checkout recovery.");
        }

        return new SubscriptionCardUpdateLinkResult(false, ErrorMessage: errorMessage);
    }

    private static bool IsCheckoutLookupFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException ||
        (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private sealed record CheckoutSubscriptionSnapshot(
        SelfServiceSubscriptionContext? Context,
        IReadOnlyList<SelfServiceSubscriptionRow> Subscriptions);
}
