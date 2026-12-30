using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseSubscriptionLedgerSelfServiceTests
{
    [TestMethod]
    public void PaystackReceiptPreservesRenewalEvidenceAndOmitsUnrelatedProviderFields()
    {
        using var original = JsonDocument.Parse("""
            {
              "event":"invoice.update","data":{
                "amount":7900,"paid":true,"domain":"live","currency":"ZAR",
                "customer":{"id":56,"email":"payer@example.invalid","phone":"private"},
                "metadata":{"invoice_action":"update","source":"invoice","custom_fields":[{"value":"private"}]},
                "plan":{"amount":7900,"name":{"hidden":"private"}},
                "subscription":{"subscription_code":"SUB_existing","next_payment_date":"2027-01-29T00:00:00Z","email_token":"private"},
                "authorization":{"authorization_code":"AUTH_shared","signature":"private","last4":"private"},
                "transaction":{"reference":"renewal","status":"success","currency":"ZAR",
                  "authorization":{"authorization_code":"AUTH_shared","bin":"private"}},
                "ip_address":"private","log":{"history":["private"]},"authorization_code":"private"
              }
            }
            """);
        var receipt = JsonSerializer.SerializeToElement(PaystackEventReceipt.Create(original.RootElement));
        Assert.DoesNotContain("private", receipt.GetRawText());
        Assert.DoesNotContain("AUTH_shared", receipt.GetRawText());
        var data = receipt.GetProperty("data");
        Assert.AreEqual(7900, data.GetProperty("amount").GetInt32());
        Assert.IsTrue(data.GetProperty("paid").GetBoolean());
        Assert.AreEqual("live", data.GetProperty("domain").GetString());
        Assert.AreEqual("payer@example.invalid", data.GetProperty("customer").GetProperty("email").GetString());
        Assert.AreEqual("update", data.GetProperty("metadata").GetProperty("invoice_action").GetString());
        Assert.AreEqual("SUB_existing", data.GetProperty("subscription").GetProperty("subscription_code").GetString());
        Assert.AreEqual("2027-01-29T00:00:00Z", data.GetProperty("subscription").GetProperty("next_payment_date").GetString());
        var transaction = data.GetProperty("transaction");
        Assert.AreEqual("renewal", transaction.GetProperty("reference").GetString());
        Assert.AreEqual("success", transaction.GetProperty("status").GetString());
        Assert.AreEqual("ZAR", transaction.GetProperty("currency").GetString());
        foreach (var entry in new[] { data, transaction })
            Assert.AreEqual("sha256:b7aac8fb8dce14f85b7ee435802455838befae68cbb986109c794ee9c444ff1f",
                entry.GetProperty("authorization").GetProperty("authorization_code").GetString());
    }

    [TestMethod]
    [DataRow("""{"event":"charge.failed","data":{"reference":"tx","authorization":{"authorization_code":"AUTH_private"}}}""")]
    [DataRow("""{ "incomplete": "AUTH_private" """)]
    public async Task PaystackFailureDoesNotStoreRawOrMalformedBody(string rawPayload)
    {
        string? failure = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual("/rest/v1/payment_webhook_failures", request.RequestUri!.AbsolutePath);
            failure = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        await CreateService(handler).RecordPaystackWebhookFailureAsync(rawPayload, "validation", "Invalid payment.");
        Assert.IsNotNull(failure);
        Assert.DoesNotContain("AUTH_private", failure);
        Assert.Contains("validation", failure);
    }

    [TestMethod]
    public async Task ScheduledRenewalUsesOriginalAuthorizationAndKeepsOnlyReceipts()
    {
        string? attempt = null;
        var handler = new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/subscriptions"))
                return JsonResponse("""
                    [{"subscription_id":"subscription","subscriber_id":"subscriber","provider":"paystack",
                      "provider_payment_id":"SUB_existing","provider_token":"AUTH_shared","authorization_reusable":true,
                      "tier_code":"all_stories_monthly","billing_amount_zar":79,"billing_period_months":1,
                      "next_renewal_at":"2026-12-01T00:00:00Z"}]
                    """);
            if (IsSupabaseGet(request, "/rest/v1/subscribers"))
                return JsonResponse("""[{"email":"payer@example.invalid"}]""");
            if (request.RequestUri!.AbsolutePath == "/transaction/charge_authorization")
                return JsonResponse("""
                    {"status":true,"data":{"status":"success","id":150,"amount":7900,"paid_at":"2026-12-01T00:00:00Z",
                      "authorization":{"authorization_code":"AUTH_shared","signature":"private"}}}
                    """);
            if (request.RequestUri.AbsolutePath == "/rest/v1/subscription_recurring_charge_attempts" &&
                request.Method == HttpMethod.Patch)
                attempt = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        await CreateService(handler).ProcessPaystackAuthorizationScheduleAsync();
        Assert.Contains("AUTH_shared", handler.PaystackChargePayloads.Single());
        Assert.IsNotNull(attempt);
        foreach (var body in new[] { attempt, handler.SubscriptionEventPayloads.Single() })
        {
            Assert.DoesNotContain("AUTH_shared", body);
            Assert.DoesNotContain("private", body);
            Assert.Contains("sha256:", body);
            Assert.Contains("7900", body);
        }
        using var update = JsonDocument.Parse(handler.SubscriptionPatchPayloads.Single());
        Assert.AreEqual(DateTimeOffset.Parse("2027-01-01T00:00:00Z"), update.RootElement.GetProperty("next_renewal_at").GetDateTimeOffset());
    }

    [TestMethod]
    [DataRow("webhook")]
    [DataRow("verify")]
    public async Task StoreOrderSavesPaymentResultWithoutProviderResponse(string source)
    {
        string? patch = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual("/rest/v1/store_orders", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Get)
                return JsonResponse("""[{"order_reference":"order","payment_status":"pending","customer_email":"payer@example.invalid","total_price_zar":79}]""");
            Assert.AreEqual(HttpMethod.Patch, request.Method);
            patch = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""[{"order_reference":"order","payment_status":"paid","total_price_zar":79}]""");
        });
        using var client = new HttpClient(handler);
        var service = new SupabaseStoreOrderService(client,
            Options.Create(new SupabaseOptions { Url = "https://store.example.invalid", SecretKey = "fixture" }),
            NullLogger<SupabaseStoreOrderService>.Instance);
        var result = await service.ApplyPaymentUpdateAsync(new StoreOrderPaymentUpdate(
            "order", "success", 7900, "ZAR", "payer@example.invalid", "tx", DateTimeOffset.UtcNow, null,
            """{"data":{"authorization":{"authorization_code":"AUTH_private"}}}""", source));
        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("paid", result.Order?.PaymentStatus);
        Assert.IsNotNull(patch);
        Assert.DoesNotContain("AUTH_private", patch);
        Assert.DoesNotContain("raw_", patch);
        using var document = JsonDocument.Parse(patch);
        Assert.AreEqual("paid", document.RootElement.GetProperty("payment_status").GetString());
        Assert.AreEqual("tx", document.RootElement.GetProperty("provider_transaction_id").GetString());
    }
}
