using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shink.Tests;

public partial class SupabaseSubscriptionLedgerSelfServiceTests
{
    [TestMethod]
    [DataRow("2001", true)]
    [DataRow("invalid", false)]
    public async Task RecoveryCard_UnusableCardCannotBeChargedThroughAnyEntryPoint(string year, bool expired)
    {
        var fixture = new CardUpdateFixture { CardExpiryYear = year, RecoveryStatus = "pending", ExposeScheduledRetry = true };
        var service = CreateService(fixture.Handler);
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.AreEqual(expired, offer.CardExpired);
        Assert.IsFalse(offer.CanUseSavedCard);
        Assert.IsFalse(offer.AwaitingPayment);
        Assert.IsFalse((await service.RetryCustomerPaymentAsync(CheckoutEmail, offer)).IsRecovered);
        Assert.IsFalse((await service.RetryCustomerPaymentAsync(CheckoutEmail, offer with { CanUseSavedCard = true })).IsRecovered);
        await service.ProcessExpiredPaymentRecoveriesAsync();
        Assert.AreEqual(expired ? "skipped" : "pending", fixture.RecoveryStatus);
        var batch = await service.RetryDueRecoveryAsync(offer.SubscriptionId, offer.RecoveryId, CheckoutEmail, "SUB_cardupdate");
        Assert.AreEqual("skipped", batch.AttemptStatus);
        fixture.RecoveryStatus = "failed";
        await service.ProcessQueuedPaystackCardUpdateAsync(fixture.Payload);
        Assert.IsTrue(fixture.HasRecovery);
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads);
        Assert.IsNull(fixture.ReservedThrough);
    }

    [TestMethod]
    public async Task RecoveryCard_ExpiredWithMissingReferenceAllowsOnlyVerificationEvenAfterCardUpdate()
    {
        var fixture = new CardUpdateFixture { RecoveryStatus = "pending", ExposeScheduledRetry = true, PaymentStatus = "queued" };
        var service = CreateService(fixture.Handler);
        await service.ProcessExpiredPaymentRecoveriesAsync();
        var reference = fixture.ChargeReferences.Single();
        fixture.ChargeReferences.Clear(); // Paystack can no longer find this reservation.
        fixture.CardExpiryYear = "2001";
        var held = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.IsTrue(held.CardExpired);
        Assert.IsTrue(held.AwaitingPayment);
        Assert.IsFalse(held.CanUseSavedCard);
        Assert.IsTrue((await service.RetryCustomerPaymentAsync(CheckoutEmail, held)).IsPending);
        await service.ProcessExpiredPaymentRecoveriesAsync();
        fixture.CardExpiryYear = "2099";
        await service.ProcessQueuedPaystackCardUpdateAsync(fixture.Payload);
        var afterUpdate = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.IsTrue(afterUpdate.AwaitingPayment);
        Assert.AreEqual(reference, afterUpdate.PreviousReference);
        Assert.IsFalse(afterUpdate.CanUseSavedCard);
        Assert.HasCount(1, fixture.Handler.PaystackChargePayloads);

        fixture.CardExpiryYear = "2001";
        fixture.ChargeReferences.Add(reference);
        fixture.PaymentStatus = "success";
        await service.ProcessExpiredPaymentRecoveriesAsync();
        Assert.IsFalse(fixture.HasRecovery);
        Assert.HasCount(1, fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    public async Task RecoveryCard_DifferentCardAtFinalCheckPreventsReservation()
    {
        var fixture = new CardUpdateFixture { ChangeCardAfterHistoryCheck = true };
        var service = CreateService(fixture.Handler);
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.IsTrue(offer.CanUseSavedCard);
        Assert.IsTrue((await service.RetryCustomerPaymentAsync(CheckoutEmail, offer)).IsPending);
        Assert.IsFalse(fixture.ProviderCardMatches);
        Assert.IsNull(fixture.ReservedThrough);
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    [DataRow("Denied by Fraud System.", false)]
    [DataRow("Account closed", false)]
    [DataRow("Expired card", false)]
    [DataRow("Insufficient funds", true)]
    public async Task RecoveryCard_OnlyRetryableDeclinesReceiveScheduledFollowUp(string reason, bool retryable)
    {
        var fixture = new CardUpdateFixture
        {
            ExposeScheduledRetry = true, RecoveryStatus = "pending", ScheduledEmailsAt = null,
            PaymentStatus = "failed", GatewayResponse = reason, DeclinedAuthorization = "AUTH_updated_card"
        };
        var emails = new TrackingSubscriptionPaymentRecoveryEmailService();
        var service = CreateService(fixture.Handler, emails);
        await service.ProcessExpiredPaymentRecoveriesAsync();
        Assert.AreEqual(retryable ? "pending" : "failed", fixture.RecoveryStatus);
        Assert.AreEqual(retryable, fixture.DueAt is not null);
        Assert.HasCount(retryable ? 0 : 1, emails.ScheduledRequests);
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.AreEqual(retryable, offer.CanUseSavedCard);
        if (!retryable)
            Assert.IsFalse((await service.RetryCustomerPaymentAsync(CheckoutEmail, offer)).IsRecovered);
        Assert.HasCount(1, fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    [DataRow("AUTH_updated_card", false)]
    [DataRow(null, false)]
    [DataRow("AUTH_old_card", true)]
    public async Task RecoveryCard_PermanentDeclineRequiresIndependentlyVerifiedReplacement(string? previousCard, bool canRecover)
    {
        var fixture = new CardUpdateFixture
        {
            PreviousPaymentStatus = "failed", GatewayResponse = "Account closed", RetryError = "Account closed",
            DeclinedAuthorization = previousCard, StoredCardMatches = true
        };
        var service = CreateService(fixture.Handler);
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.AreEqual(canRecover, offer.CanUseSavedCard);
        await service.ProcessQueuedPaystackCardUpdateAsync(fixture.Payload);
        Assert.AreEqual(!canRecover, fixture.HasRecovery);
        Assert.HasCount(canRecover ? 1 : 0, fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    public async Task RecoveryCard_ExpiredCardCannotOverwriteConcurrentReservation()
    {
        var fixture = new CardUpdateFixture
        {
            CardExpiryYear = "2001", ExposeScheduledRetry = true, RecoveryStatus = "pending", ConcurrentReservation = true
        };
        var service = CreateService(fixture.Handler);
        await service.ProcessExpiredPaymentRecoveriesAsync();
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.AreEqual("customer-retry-concurrent", offer.PreviousReference);
        Assert.IsTrue(offer.AwaitingPayment);
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    [DataRow("failed", "Account closed", "AUTH_updated_card", "skipped")]
    [DataRow("failed", "Denied by Fraud System.", null, "skipped")]
    [DataRow("failed", "Account closed", "AUTH_old_card", "succeeded")]
    [DataRow("failed", "Insufficient funds", "AUTH_updated_card", "succeeded")]
    [DataRow("queued", null, null, "pending")]
    [DataRow("success", null, null, "pending")]
    public async Task RecoveryCard_VerifiesOriginalInvoiceTransactionBeforeRetry(string status, string? reason,
        string? authorization, string expected)
    {
        var fixture = new CardUpdateFixture
        {
            ExposeScheduledRetry = true, RecoveryStatus = "pending", PreviousPaymentStatus = null,
            HistoricalAttempts = """[{"event_type":"invoice.payment_failed","payload":{"data":{"transaction":{"reference":"previous-retry"}}}}]""",
            HistoricalStatus = status, GatewayResponse = reason, DeclinedAuthorization = authorization
        };
        await CreateService(fixture.Handler).ProcessExpiredPaymentRecoveriesAsync();
        Assert.AreEqual(expected, fixture.RecoveryStatus);
        Assert.HasCount(expected == "succeeded" ? 1 : 0, fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    [DataRow(true, "INV_current", true)]
    [DataRow(true, "INV_other", false)]
    [DataRow(false, "INV_current", false)]
    public async Task RecoveryCard_EmptyFailureReceiptRequiresMatchingInvoiceWithoutTransaction(
        bool noTransaction, string code, bool expected)
    {
        var fixture = new CardUpdateFixture
        {
            NoInvoiceTransaction = noTransaction,
            HistoricalAttempts = """[{"event_type":"invoice.payment_failed","payload":{"data":{"invoice_code":"INVOICE","transaction":{}}}}]"""
                .Replace("INVOICE", code)
        };
        await CreateService(fixture.Handler).ProcessQueuedPaystackCardUpdateAsync(fixture.Payload);
        Assert.AreEqual(!expected, fixture.HasRecovery);
        Assert.HasCount(expected ? 1 : 0, fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    public async Task RecoveryCard_LostReferenceCannotHideHistoricalDeclineOrPendingPayment()
    {
        var fixture = new CardUpdateFixture
        {
            ExposeScheduledRetry = true, RecoveryStatus = "pending", HistoricalStatus = "failed",
            HistoricalAttempts = """[{"event_status":"failed","payload":{"retry_reference":"previous-retry"}}]""",
            GatewayResponse = "Account closed", DeclinedAuthorization = "AUTH_updated_card"
        };
        var service = CreateService(fixture.Handler);
        var offer = (await service.AssessSubscriptionCheckoutAsync(CheckoutEmail, null)).CustomerRecovery!;
        Assert.IsFalse((await service.RetryCustomerPaymentAsync(CheckoutEmail, offer)).IsRecovered);
        fixture.HistoricalAttempts = """
            [{"event_status":"failed","payload":{"retry_reference":"previous-retry"}},
             {"event_status":"queued","payload":{"retry_reference":"unconfirmed-reference"}}]
            """;
        await service.ProcessExpiredPaymentRecoveriesAsync();
        Assert.AreEqual("pending", fixture.RecoveryStatus);
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads);
    }

    [TestMethod]
    public async Task RecoveryCard_VerifiedDeclineBlocksStaleScheduledRetryWithoutStoredError()
    {
        var fixture = new CardUpdateFixture
        {
            RecoveryStatus = "pending", ExposeScheduledRetry = true, PreviousPaymentStatus = "failed",
            GatewayResponse = "Denied by Fraud System.", DeclinedAuthorization = "AUTH_updated_card"
        };
        await CreateService(fixture.Handler).ProcessExpiredPaymentRecoveriesAsync();
        Assert.AreEqual("skipped", fixture.RecoveryStatus);
        Assert.IsNull(fixture.ReservedThrough);
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads);
    }
}
