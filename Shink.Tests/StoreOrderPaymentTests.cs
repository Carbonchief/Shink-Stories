using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class StoreOrderPaymentTests
{
    private const string Paid = """
        [{"order_reference":"order","customer_email":"buyer@example.invalid","total_price_zar":79,
          "payment_status":"paid","provider_transaction_id":"123","paid_at":"2026-12-01T12:00:00Z"}]
        """;
    private const string Pending = """
        [{"order_reference":"order","customer_email":"buyer@example.invalid","total_price_zar":79,"payment_status":"pending"}]
        """;

    private static StoreOrderPaymentUpdate Callback(string status) =>
        new("order", status, 7900, "ZAR", "buyer@example.invalid", "123", null, null, "{}", "verify");

    private static SupabaseStoreOrderService CreateService(HttpClient client) =>
        new(client, Options.Create(new SupabaseOptions { Url = "https://store.example.invalid", SecretKey = "fixture" }),
            NullLogger<SupabaseStoreOrderService>.Instance);

    [TestMethod]
    [DataRow("pending")]
    [DataRow("failed")]
    [DataRow("cancelled")]
    [DataRow("success")]
    public async Task SettledOrderRetainsOriginalReceipt(string status)
    {
        using var client = new HttpClient(new OrderHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return Paid;
        }));
        var result = await CreateService(client).ApplyPaymentUpdateAsync(Callback(status) with { ProviderTransactionId = "late" });

        AssertPaidWithoutNotification(result);
    }

    [TestMethod]
    [DataRow(7901, "ZAR", "buyer@example.invalid")]
    [DataRow(7900, "USD", "buyer@example.invalid")]
    [DataRow(7900, "ZAR", "other@example.invalid")]
    public async Task ReplayStillValidatesAmountCurrencyAndOwner(int amount, string currency, string email)
    {
        using var client = new HttpClient(new OrderHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return Paid;
        }));
        var update = Callback("success") with { AmountInCents = amount, Currency = currency, CustomerEmail = email };
        var result = await CreateService(client).ApplyPaymentUpdateAsync(update);

        Assert.IsFalse(result.IsSuccess);
        Assert.IsFalse(result.StatusChanged);
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("failed")]
    [DataRow("cancelled")]
    public async Task WebhookSettlesBetweenCallbackReadAndWrite(string callbackStatus)
    {
        // Pause the callback before its write while the webhook commits its settlement.
        var reads = 0;
        var writes = 0;
        var handler = new OrderHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                return writes == 0 ? Pending : Paid;
            }

            Assert.AreEqual(HttpMethod.Patch, request.Method);
            StringAssert.Contains(request.RequestUri!.Query, "order_reference=eq.order&payment_status=neq.paid");
            return ++writes == 1 ? Paid : "[]";
        });
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        handler.BeforeFirstPatch = async () =>
        {
            var winner = await service.RecordPaystackWebhookAsync("""
                {"event":"charge.success","data":{"id":123,"amount":7900,"currency":"ZAR","reference":"order",
                  "customer":{"email":"buyer@example.invalid"},"metadata":{"checkout_kind":"store"}}}
                """);
            Assert.IsTrue(winner.IsSuccess && winner.StatusChanged && !winner.WasAlreadyPaid);
            Assert.AreEqual("paid", winner.Order?.PaymentStatus);
        };
        var loser = await service.ApplyPaymentUpdateAsync(Callback(callbackStatus));

        AssertPaidWithoutNotification(loser);
        Assert.AreEqual(3, reads);
        Assert.AreEqual(2, writes);
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow(Pending)]
    public async Task EmptyPatchWithoutConfirmedSettlementFails(string reread)
    {
        var reads = 0;
        using var client = new HttpClient(new OrderHandler(request =>
            request.Method == HttpMethod.Get ? (++reads == 1 ? Pending : reread) : "[]"));

        var result = await CreateService(client).ApplyPaymentUpdateAsync(Callback("success"));

        Assert.IsFalse(result.IsSuccess);
        Assert.IsFalse(result.StatusChanged);
        Assert.AreEqual(2, reads);
    }

    private static void AssertPaidWithoutNotification(StoreOrderPaymentUpdateResult result)
    {
        Assert.IsTrue(result.IsSuccess && result.WasAlreadyPaid && !result.StatusChanged);
        Assert.AreEqual("paid", result.Order?.PaymentStatus);
        Assert.AreEqual("123", result.Order?.ProviderTransactionId);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), result.Order?.PaidAt);
    }

    private sealed class OrderHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        public Func<Task>? BeforeFirstPatch { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual("/rest/v1/store_orders", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Patch && BeforeFirstPatch is { } run)
            {
                BeforeFirstPatch = null;
                await run();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) };
        }
    }
}
