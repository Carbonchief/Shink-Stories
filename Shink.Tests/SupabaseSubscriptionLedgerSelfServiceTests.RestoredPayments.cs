using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseSubscriptionLedgerSelfServiceTests
{
    [TestMethod]
    [DataRow(true, 30)]
    [DataRow(true, 0)]
    [DataRow(false, 0)]
    public async Task PaystackPaymentConfirmation_RestoresAccessSilentlyButConfirmsNewPayments(
        bool isRestore, int paymentAgeDays)
    {
        var fixture = new RestoredPaymentFixture();
        var paidAt = DateTimeOffset.UtcNow.AddDays(-paymentAgeDays).AddMinutes(-1);
        var payload = RestoredPaymentPayload(paidAt);
        var service = CreateService(fixture.Handler, notificationEmailService: fixture.Notifications);

        var result = isRestore
            ? await service.RecordRecoveredPaystackEventAsync(payload)
            : await service.RecordPaystackEventAsync(payload);

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual(RestoredPaymentFixture.SubscriptionId, result.SubscriptionId);
        Assert.IsTrue(fixture.Processed, "Restores must still finish the durable payment event.");
        Assert.HasCount(1, fixture.Handler.SubscriptionCreatePayloads);
        using var saved = JsonDocument.Parse(fixture.Handler.SubscriptionCreatePayloads.Single());
        Assert.AreEqual("active", saved.RootElement.GetProperty("status").GetString());
        Assert.AreEqual(paidAt, saved.RootElement.GetProperty("subscribed_at").GetDateTimeOffset());
        Assert.AreEqual(paidAt.AddMonths(12), saved.RootElement.GetProperty("next_renewal_at").GetDateTimeOffset());
        Assert.IsEmpty(fixture.Handler.PaystackChargePayloads, "Restoring a verified payment must not charge again.");

        // A delayed callback/webhook after a restore uses the normal entry point.
        // It must share the completed event, including across service instances.
        var repeated = await CreateService(fixture.Handler, notificationEmailService: fixture.Notifications)
            .RecordPaystackEventAsync(payload);
        Assert.IsTrue(repeated.IsSuccess, repeated.ErrorMessage);
        Assert.AreEqual(result.SubscriptionId, repeated.SubscriptionId);
        Assert.HasCount(1, fixture.Handler.SubscriptionCreatePayloads);
        Assert.HasCount(isRestore ? 0 : 1, fixture.Notifications.Confirmations);
        Assert.HasCount(isRestore ? 0 : 1, fixture.Notifications.Alerts);
        if (!isRestore)
        {
            Assert.AreEqual("Paid subscription confirmed", fixture.Notifications.Alerts.Single().Title);
            Assert.AreEqual("ouer@example.com", fixture.Notifications.Confirmations.Single().Email);
        }
    }

    [TestMethod]
    [DataRow("create", true, false)]
    [DataRow("create", false, false)]
    [DataRow("update", true, false)]
    [DataRow("update", false, false)]
    [DataRow("create", true, true)]
    [DataRow("create", false, true)]
    [DataRow("create", true, false, "invoice", "old-checkout-key")]
    [DataRow("update", false, false, "invoice", null)]
    public async Task PaystackInvoiceRenewal_ReactivatesOriginalInEitherOrder(
        string action, bool chargeFirst, bool interruptLink, string? source = null, string? subscriptionKey = null)
    {
        const string subscriptionId = RestoredPaymentFixture.SubscriptionId;
        const string code = "SUB_existing";
        const string reference = "renewal-reference";
        var paidAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var nextPayment = paidAt.AddMonths(1).AddMinutes(-8);
        var charge = JsonSerializer.Serialize(new
        {
            @event = "charge.success",
            data = new { id = 123456, reference, status = "success", amount = 7900, paid_at = paidAt,
                customer = new { email = "payer@example.com" }, authorization = new { authorization_code = "AUTH_shared" },
                metadata = new { invoice_action = action, source, subscription_key = subscriptionKey },
                plan = new { interval = "monthly", amount = 7900 } }
        });
        var invoice = JsonSerializer.Serialize(new
        {
            @event = "invoice." + action,
            data = new { transaction = new { reference }, paid = 1, amount = 7900, paid_at = paidAt, status = "success",
                customer = new { email = "payer@example.com" }, subscription = new { subscription_code = code, next_payment_date = nextPayment } }
        });

        var events = new Dictionary<string, JsonObject>();
        var agreementUpdates = new List<string>();
        var handler = new RecordingHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var body = request.Content is null ? null :
                JsonNode.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult())!.AsObject();
            if (path == "/rest/v1/subscription_events")
            {
                if (request.Method == HttpMethod.Post)
                {
                    var key = body!["event_dedupe_key"]!.ToString();
                    body["event_id"] = key;
                    return JsonResponse(events.TryAdd(key, body) ? JsonSerializer.Serialize(new[] { body }) : "[]");
                }
                if (query["event_dedupe_key"] is { } dedupeFilter)
                    return JsonResponse(JsonSerializer.Serialize(new[] { events[dedupeFilter[3..]] }));
                if (query["event_id"] is { } idFilter)
                {
                    var row = events[idFilter[3..]];
                    foreach (var field in body!) row[field.Key] = field.Value?.DeepClone();
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                if (request.Method == HttpMethod.Get)
                {
                    StringAssert.Contains(query["or"]!, "transaction->>reference.eq.\"renewal-reference\"");
                    Assert.AreEqual("eq.processed", query["processing_status"]);
                    return JsonResponse(JsonSerializer.Serialize(events.Values.Where(e =>
                        e["event_type"]!.ToString() == "invoice." + action && e["processing_status"]!.ToString() == "processed")));
                }
                Assert.AreEqual("eq." + reference, query["provider_payment_id"]);
                Assert.AreEqual("is.null", query["subscription_id"]);
                Assert.AreEqual("eq.charge.success", query["event_type"]);
                if (interruptLink && events.Count == 2)
                {
                    interruptLink = false;
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }
                foreach (var row in events.Values.Where(e => e["provider_payment_id"]?.ToString() == reference &&
                    e["subscription_id"] is null && e["processing_status"]!.ToString() == "processed"))
                {
                    row["subscription_id"] = body!["subscription_id"]!.DeepClone();
                    row["provider_payment_id"] = body["provider_payment_id"]!.DeepClone();
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path == "/rest/v1/subscriptions" && query["provider_payment_id"] == "eq." + code)
            {
                if (request.Method == HttpMethod.Patch)
                {
                    agreementUpdates.Add(body!.ToJsonString());
                    return JsonResponse($$"""[{"subscription_id":"{{subscriptionId}}"}]""");
                }
                return JsonResponse($$"""[{"subscription_id":"{{subscriptionId}}","subscriber_id":"original-owner","provider":"paystack","provider_payment_id":"{{code}}","tier_code":"all_stories_monthly","status":"failed"}]""");
            }
            if (path == "/rest/v1/subscribers" && request.Method == HttpMethod.Get)
                return JsonResponse("""[{"email":"listener@example.com","first_name":"Listener"}]""");
            if (request.Method == HttpMethod.Get) return JsonResponse("[]");
            if (request.Method == HttpMethod.Patch) return new HttpResponseMessage(HttpStatusCode.NoContent);
            Assert.Fail($"Unexpected {request.Method} to {path}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var notifications = new RestoredPaymentNotifications();
        var service = CreateService(handler, notificationEmailService: notifications);
        var first = await service.RecordPaystackEventAsync(chargeFirst ? charge : invoice);
        Assert.IsTrue(first.IsSuccess, first.ErrorMessage);
        Assert.AreEqual(chargeFirst, first.IsDeferred);
        var secondPayload = chargeFirst ? invoice : charge;
        var expectRetry = interruptLink;
        var second = await service.RecordPaystackEventAsync(secondPayload);
        if (expectRetry)
        {
            Assert.IsFalse(second.IsSuccess);
            second = await CreateService(handler, notificationEmailService: notifications).RecordPaystackEventAsync(secondPayload);
        }
        Assert.IsTrue(second.IsSuccess, second.ErrorMessage);
        foreach (var payload in new[] { charge, invoice })
        {
            var replay = await service.RecordPaystackEventAsync(payload);
            Assert.IsTrue(replay.IsSuccess, replay.ErrorMessage);
            Assert.AreEqual(subscriptionId, replay.SubscriptionId);
        }
        Assert.HasCount(2, events);
        Assert.IsTrue(handler.SubscriptionEventPayloads.All(body => !body.Contains("AUTH_shared", StringComparison.Ordinal)),
            "Neither the processing claim nor the final receipt should copy the reusable token.");
        Assert.IsTrue(handler.SubscriptionEventPayloads.Any(body => body.Contains(
            "sha256:b7aac8fb8dce14f85b7ee435802455838befae68cbb986109c794ee9c444ff1f", StringComparison.Ordinal)));
        foreach (var row in events.Values)
        {
            Assert.AreEqual(subscriptionId, row["subscription_id"]!.ToString());
            Assert.AreEqual(code, row["provider_payment_id"]!.ToString());
            Assert.AreEqual("processed", row["processing_status"]!.ToString());
        }
        Assert.IsEmpty(handler.SubscriptionCreatePayloads);
        using var saved = JsonDocument.Parse(agreementUpdates.Single());
        Assert.AreEqual("active", saved.RootElement.GetProperty("status").GetString());
        Assert.AreEqual(nextPayment, saved.RootElement.GetProperty("next_renewal_at").GetDateTimeOffset());
        Assert.IsEmpty(notifications.Confirmations);
        Assert.IsEmpty(notifications.Alerts);
    }

    [TestMethod]
    public async Task PaystackPaymentRestore_PersistenceFailureStillReportsOperationalError()
    {
        var fixture = new RestoredPaymentFixture { FailSubscriptionWrite = true };
        var result = await CreateService(fixture.Handler, notificationEmailService: fixture.Notifications)
            .RecordRecoveredPaystackEventAsync(RestoredPaymentPayload(DateTimeOffset.UtcNow.AddDays(-30)));

        Assert.IsFalse(result.IsSuccess);
        Assert.IsFalse(fixture.Processed);
        Assert.IsEmpty(fixture.Notifications.Confirmations);
        Assert.HasCount(1, fixture.Notifications.Alerts);
        Assert.AreEqual("Paystack subscription persist failed", fixture.Notifications.Alerts.Single().Title);
    }

    private static string RestoredPaymentPayload(DateTimeOffset paidAt) => JsonSerializer.Serialize(new
    {
        @event = "charge.success",
        data = new
        {
            id = 6228020470,
            status = "success",
            reference = "schink-stories-jaarliks-existing-payment",
            amount = 79000,
            paid_at = paidAt,
            customer = new { email = "ouer@example.com" },
            metadata = new
            {
                plan_slug = "schink-stories-jaarliks",
                tier_code = "all_stories_yearly",
                billing_period_months = 12
            }
        }
    });

    private sealed class RestoredPaymentFixture
    {
        public const string SubscriptionId = "22222222-2222-2222-2222-222222222222";
        public RecordingHandler Handler { get; }
        public RestoredPaymentNotifications Notifications { get; } = new();
        public bool FailSubscriptionWrite { get; init; }
        public bool Processed { get; private set; }
        private string? _dedupeKey;

        public RestoredPaymentFixture()
        {
            Handler = new RecordingHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/rest/v1/subscription_events")
                {
                    if (request.Method == HttpMethod.Post)
                    {
                        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                        var key = body.RootElement.GetProperty("event_dedupe_key").GetString();
                        if (_dedupeKey is not null)
                        {
                            Assert.AreEqual(_dedupeKey, key);
                            return JsonResponse("[]");
                        }
                        _dedupeKey = key;
                        return JsonResponse("""[{"event_id":"payment-event","processing_status":"processing"}]""");
                    }
                    if (request.Method == HttpMethod.Get)
                    {
                        Assert.IsNotNull(_dedupeKey);
                        StringAssert.Contains(request.RequestUri.Query, $"event_dedupe_key=eq.{Uri.EscapeDataString(_dedupeKey)}");
                        return JsonResponse(JsonSerializer.Serialize(new[] { new
                        {
                            event_id = "payment-event",
                            subscription_id = SubscriptionId,
                            processing_status = Processed ? "processed" : "processing"
                        } }));
                    }
                    if (request.Method == HttpMethod.Patch)
                    {
                        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                        Processed = body.RootElement.GetProperty("processing_status").GetString() == "processed";
                        return new HttpResponseMessage(HttpStatusCode.NoContent);
                    }
                }
                if (request.Method == HttpMethod.Get) return JsonResponse("[]");
                if (path == "/rest/v1/subscribers" && request.Method == HttpMethod.Post)
                    return JsonResponse("""[{"subscriber_id":"11111111-1111-1111-1111-111111111111"}]""");
                if (path == "/rest/v1/subscriptions" && request.Method == HttpMethod.Post)
                    return FailSubscriptionWrite
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : JsonResponse($$"""[{"subscription_id":"{{SubscriptionId}}"}]""");
                if (request.Method == HttpMethod.Patch || path == "/rest/v1/payment_webhook_failures")
                    return new HttpResponseMessage(HttpStatusCode.NoContent);

                Assert.Fail($"Unexpected request: {request.Method} {request.RequestUri}");
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
        }
    }

    private sealed class RestoredPaymentNotifications : ISubscriptionNotificationEmailService
    {
        public List<SubscriptionConfirmationEmailRequest> Confirmations { get; } = [];
        public List<AdminOpsAlertEmailRequest> Alerts { get; } = [];

        public Task SendSubscriptionConfirmationAsync(SubscriptionConfirmationEmailRequest request, CancellationToken cancellationToken = default)
        {
            Confirmations.Add(request);
            return Task.CompletedTask;
        }

        public Task SendAdminOpsAlertAsync(AdminOpsAlertEmailRequest request, CancellationToken cancellationToken = default)
        {
            Alerts.Add(request);
            return Task.CompletedTask;
        }

        public Task SendSubscriptionEndedAsync(SubscriptionEndedEmailRequest request, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
