using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseSubscriptionLedgerSelfServiceTests
{
    private const string RetiredId = "22222222-2222-2222-2222-222222222222";
    private const string AgreementId = "33333333-3333-3333-3333-333333333333";
    private const string RetiredMarker = """
        {"subscription_id":"22222222-2222-2222-2222-222222222222","provider_payment_id":"invoice-ref",
         "payload":{"canonical_subscription_id":"33333333-3333-3333-3333-333333333333","canonical_subscription_code":"SUB_real"}}
        """;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RetiredPaystackDuplicate_OnlyOriginalAgreementOffersRecovery(bool retiredFirst)
    {
        var agreement = JsonNode.Parse(CanonicalAgreementRow("active"))!;
        agreement["billing_amount_zar"] = 55;
        var retired = RetiredInvoiceRow();
        var handler = RetiredDuplicateHandler(
            retiredFirst ? $"[{retired},{agreement}]" : $"[{agreement},{retired}]",
            () => JsonResponse($"[{RetiredMarker}]"), "attention", unpaidInvoice: true);

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, null);

        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.CustomerPaymentRetry, result.TransitionKind);
        Assert.AreEqual(AgreementId, result.CustomerRecovery?.SubscriptionId);
        Assert.AreEqual(55m, result.CustomerRecovery?.AmountZar);
        Assert.AreEqual("SUB_real", result.PaystackRecoverySubscriptionCode);
        CollectionAssert.AreEqual(new[] { "/subscription/SUB_real" }, handler.PaystackLookups);
        Assert.IsEmpty(handler.PaystackChargePayloads);
    }

    [TestMethod]
    [DataRow(true, "active", "active", SubscriptionCheckoutTransitionKinds.PlanChange)]
    [DataRow(false, "active", "active", SubscriptionCheckoutTransitionKinds.PlanChange)]
    [DataRow(true, "failed", "non-renewing", SubscriptionCheckoutTransitionKinds.NewCheckout)]
    [DataRow(true, "failed", "attention", SubscriptionCheckoutTransitionKinds.BillingVerificationRequired)]
    [DataRow(true, "failed", "unavailable", SubscriptionCheckoutTransitionKinds.BillingVerificationRequired)]
    public async Task RetiredPaystackDuplicate_StillChecksCanonicalAgreement(
        bool retiredFirst, string localStatus, string providerStatus, string expected)
    {
        var retired = RetiredInvoiceRow();
        var agreement = CanonicalAgreementRow(localStatus);
        var handler = RetiredDuplicateHandler(
            retiredFirst ? $"[{retired},{agreement}]" : $"[{agreement},{retired}]",
            () => JsonResponse($"[{RetiredMarker}]"), providerStatus);

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, "story_corner_monthly");

        Assert.AreEqual(expected, result.TransitionKind);
        CollectionAssert.AreEqual(new[] { "/subscription/SUB_real" }, handler.PaystackLookups);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("ambiguous")]
    [DataRow("other-row")]
    [DataRow("other-reference")]
    [DataRow("other-agreement")]
    [DataRow("other-code")]
    [DataRow("malformed")]
    [DataRow("unavailable")]
    public async Task RetiredPaystackDuplicate_UnverifiedMarkerBlocksCheckout(string reason)
    {
        var handler = RetiredDuplicateHandler($"[{RetiredInvoiceRow()},{CanonicalAgreementRow()}]", () => reason switch
        {
            "missing" => JsonResponse("[]"),
            "ambiguous" => JsonResponse($"[{RetiredMarker},{RetiredMarker}]"),
            "other-row" => JsonResponse($"[{RetiredMarker.Replace(RetiredId, AgreementId)}]"),
            "other-reference" => JsonResponse($"[{RetiredMarker.Replace("invoice-ref", "other-ref")}]"),
            "other-agreement" => JsonResponse($"[{RetiredMarker.Replace(AgreementId, RetiredId)}]"),
            "other-code" => JsonResponse($"[{RetiredMarker.Replace("SUB_real", "SUB_other")}]"),
            "malformed" => JsonResponse("["),
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        });

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, CheckoutTier);

        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, result.TransitionKind);
    }

    [TestMethod]
    [DataRow("status", "active")]
    [DataRow("status", "failed")]
    [DataRow("source_system", "wordpress_pmpro")]
    [DataRow("tier_code", "all_stories_monthly")]
    [DataRow("provider_transaction_id", null)]
    [DataRow("provider_transaction_id", "SUB_another")]
    [DataRow("cancelled_at", null)]
    [DataRow("next_renewal_at", null)]
    [DataRow("cancelled_at", "2099-01-01T00:00:00Z")]
    [DataRow("next_renewal_at", "2099-01-01T00:00:00Z")]
    public async Task RetiredPaystackDuplicate_IneligibleHistoryBlocksWithoutMarkerLookup(string field, string? value)
    {
        var row = RetiredInvoiceRow();
        row[field] = value;
        var handler = RetiredDuplicateHandler($"[{row},{CanonicalAgreementRow()}]", null);

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, CheckoutTier);

        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, result.TransitionKind);
    }

    [TestMethod]
    public async Task RetiredPaystackDuplicate_StoppedAgreementWithUnresolvedPaymentCannotBeReplaced()
    {
        var handler = RetiredDuplicateHandler($"[{RetiredInvoiceRow()},{CanonicalAgreementRow()}]",
            () => JsonResponse($"[{RetiredMarker}]"), pending: true);
        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, CheckoutTier);
        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, result.TransitionKind);
    }

    [TestMethod]
    public async Task RetiredPaystackDuplicate_NoAgreementOnSubscriberBlocksWithoutMarkerLookup()
    {
        var handler = RetiredDuplicateHandler($"[{RetiredInvoiceRow()}]", null);

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, CheckoutTier);

        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, result.TransitionKind);
    }

    [TestMethod]
    public async Task RetiredPaystackDuplicate_UnrelatedUnresolvedPaymentStillBlocksCheckout()
    {
        var other = CheckoutHistoryRow("failed", "other-ref");
        var handler = RetiredDuplicateHandler($"[{RetiredInvoiceRow()},{CanonicalAgreementRow()},{other}]",
            () => JsonResponse($"[{RetiredMarker}]"));

        var result = await CreateService(handler).AssessSubscriptionCheckoutAsync(CheckoutEmail, CheckoutTier);

        Assert.AreEqual(SubscriptionCheckoutTransitionKinds.BillingVerificationRequired, result.TransitionKind);
        CollectionAssert.AreEqual(new[] { "/subscription/SUB_real" }, handler.PaystackLookups);
    }

    private static JsonObject RetiredInvoiceRow() => new()
    {
        ["subscription_id"] = RetiredId, ["tier_code"] = "story_corner_monthly", ["provider"] = "paystack",
        ["source_system"] = "shink_app", ["recurring_billing_mode"] = "provider_subscription",
        ["provider_payment_id"] = "invoice-ref", ["provider_transaction_id"] = "1234", ["status"] = "cancelled",
        ["next_renewal_at"] = "2023-01-01T00:00:00Z", ["cancelled_at"] = "2024-01-01T00:00:00Z"
    };

    private static string CanonicalAgreementRow(string status = "failed") => JsonSerializer.Serialize(new
    {
        subscription_id = AgreementId, tier_code = CheckoutTier, provider = "paystack",
        source_system = "shink_app", recurring_billing_mode = "provider_subscription",
        provider_payment_id = "SUB_real", provider_token = "AUTH_card", status,
        next_renewal_at = "2099-01-01T00:00:00Z"
    });

    private static RecordingHandler RetiredDuplicateHandler(
        string rows, Func<HttpResponseMessage>? markerResponse, string providerStatus = "non-renewing",
        bool pending = false, bool unpaidInvoice = false) => new(request =>
    {
        Assert.AreEqual(HttpMethod.Get, request.Method);
        if (IsSupabaseGet(request, "/rest/v1/subscription_events"))
        {
            var query = request.RequestUri!.Query;
            Assert.Contains($"subscription_id=eq.{RetiredId}", query);
            Assert.Contains("provider=eq.paystack", query);
            Assert.Contains("event_type=eq.paystack.duplicate_retired", query);
            Assert.Contains("processing_status=eq.processed", query);
            Assert.Contains("event_status=eq.confirmed", query);
            Assert.Contains("limit=2", query);
            return markerResponse?.Invoke() ?? throw new AssertFailedException("Unexpected retirement lookup.");
        }

        return request.RequestUri!.AbsolutePath switch
        {
            "/rest/v1/subscribers" => JsonResponse("""[{"subscriber_id":"11111111-1111-1111-1111-111111111111"}]"""),
            "/rest/v1/subscriptions" => JsonResponse(rows),
            "/rest/v1/subscription_payment_pauses" => JsonResponse("[]"),
            "/rest/v1/subscription_payment_recoveries" when unpaidInvoice => JsonResponse("""
                [{"recovery_id":"test-debt","provider_payment_id":"SUB_real","authorization_retry_status":"failed",
                  "first_failed_at":"2026-12-28T09:31:00Z"}]
                """),
            "/rest/v1/subscription_payment_recoveries" => JsonResponse(pending
                ? """[{"authorization_retry_status":"pending","authorization_retry_reference":"unresolved"}]""" : "[]"),
            "/subscription/SUB_real" when unpaidInvoice => JsonResponse("""
                {"status":true,"data":{"subscription_code":"SUB_real","status":"attention","next_payment_date":"2099-01-28T09:31:00Z",
                 "customer":{"email":"ouer@example.com"},"plan":{"currency":"ZAR"},"authorization":{"authorization_code":"AUTH_card","reusable":true},
                 "most_recent_invoice":{"status":"failed","paid":false,"amount":5500,"period_start":"2026-12-28T00:00:00Z","period_end":"2027-01-28T00:00:00Z"}}}
                """),
            "/subscription/SUB_real" => providerStatus == "unavailable"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : PaystackAgreement("SUB_real", providerStatus),
            _ => throw new AssertFailedException($"Unexpected request {request.RequestUri.AbsolutePath}.")
        };
    });
}
