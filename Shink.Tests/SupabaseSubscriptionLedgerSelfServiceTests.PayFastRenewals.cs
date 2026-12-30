using System.Net;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseSubscriptionLedgerSelfServiceTests
{
    [TestMethod]
    [DataRow(401)]
    [DataRow(403)]
    public async Task PayFastRenewal_MerchantRejectionStopsBatchWithoutApplyingAnything(int status)
    {
        var calls = 0;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (IsSupabaseGet(request, "/rest/v1/payfast_renewal_candidates"))
            {
                return JsonResponse(JsonSerializer.Serialize(new[] { "123", "456" }.Select(id => new
                {
                    failure_id = Guid.NewGuid(), subscription_id = Guid.NewGuid(),
                    provider_payment_id = "agreement", provider_transaction_id = id,
                    provider_token = Guid.NewGuid().ToString(), billing_amount_zar = 55m
                })));
            }

            Assert.AreEqual("/process/query/123", request.RequestUri!.AbsolutePath);
            calls++;
            return new HttpResponseMessage((HttpStatusCode)status);
        });

        await CreateService(handler).ReconcilePayFastRenewalsAsync();
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("unverified", true)]
    [DataRow("unavailable", true)]
    [DataRow("malformed", true)]
    [DataRow("clear", false)]
    public async Task PayFastRenewal_CheckoutChecksOnlyTheExistingAgreement(string response, bool blocked)
    {
        const string subscription = "22222222-2222-4222-8222-222222222222";
        var lookups = 0;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (IsSupabaseGet(request, "/rest/v1/subscribers"))
                return JsonResponse("""[{"subscriber_id":"11111111-1111-4111-8111-111111111111"}]""");
            if (IsSupabaseGet(request, "/rest/v1/subscriptions"))
                return JsonResponse($$"""
                    [{"subscription_id":"{{subscription}}","tier_code":"all_stories_monthly","provider":"payfast",
                      "provider_payment_id":"agreement","provider_token":"token","status":"active",
                      "next_renewal_at":"{{DateTimeOffset.UtcNow.AddDays(-1):O}}"}]
                    """);

            Assert.IsTrue(IsSupabaseGet(request, "/rest/v1/payfast_renewal_candidates"));
            StringAssert.Contains(request.RequestUri!.Query, $"subscription_id=in.({subscription})");
            lookups++;
            return response switch
            {
                "unavailable" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "malformed" => JsonResponse("{}"),
                "clear" => JsonResponse("[]"),
                _ => JsonResponse($$"""[{"subscription_id":"{{subscription}}"}]""")
            };
        });
        var assessment = await CreateService(handler).AssessSubscriptionCheckoutAsync("x@example.invalid", "all_stories_yearly");
        Assert.AreEqual(1, lookups);
        Assert.AreEqual(blocked, SubscriptionCheckoutTransitionKinds.BlocksCheckout(assessment.TransitionKind));
        Assert.AreEqual(blocked ? SubscriptionCheckoutTransitionKinds.BillingVerificationRequired
            : SubscriptionCheckoutTransitionKinds.BillingStatusUncertain, assessment.TransitionKind);
    }

    [TestMethod]
    [DataRow("verified")]
    [DataRow("pending")]
    [DataRow("wrong reference")]
    [DataRow("wrong transaction")]
    [DataRow("wrong amount")]
    [DataRow("wrong agreement price")]
    [DataRow("wrong token")]
    [DataRow("wrong frequency")]
    [DataRow("cancelled")]
    [DataRow("missing date")]
    [DataRow("provider down")]
    [DataRow("missing response")]
    [DataRow("malformed")]
    public async Task PayFastRenewal_OnlyIndependentMatchingProviderReadsCanApplyOnce(string scenario)
    {
        const string token = "12345678-1111-4444-8888-123456789abc";
        var candidate = new
        {
            failure_id = Guid.NewGuid(),
            subscription_id = Guid.NewGuid(),
            provider_payment_id = "ref01",
            provider_transaction_id = "12345",
            provider_token = token,
            billing_amount_zar = 55m
        };
        var calls = 0;
        var checks = 0;
        var handler = new RecordingHandler(request =>
        {
            var uri = request.RequestUri!;
            if (IsSupabaseGet(request, "/rest/v1/payfast_renewal_candidates"))
            {
                return JsonResponse(JsonSerializer.Serialize(new[] { candidate, candidate }));
            }

            if (uri.Host == "api.payfast.co.za")
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.IsTrue(request.Headers.Contains("signature"));
                Assert.AreEqual("10000100", request.Headers.GetValues("merchant-id").Single());
                Assert.AreEqual("?testing=true", uri.Query);
                checks++;
                if (uri.AbsolutePath == "/process/query/12345")
                {
                    return scenario switch
                    {
                        "provider down" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                        "missing response" => JsonResponse("{}"),
                        "malformed" => JsonResponse("{"),
                        _ => ProviderResponse(new
                        {
                            status = scenario == "pending" ? "PENDING" : "COMPLETE",
                            pf_payment_id = scenario == "wrong transaction" ? 23456 : 12345,
                            m_payment_id = scenario == "wrong reference" ? "ref02" : "ref01",
                            amount = scenario == "wrong amount" ? 55 : 5500
                        })
                    };
                }

                Assert.AreEqual($"/subscriptions/{token}/fetch", uri.AbsolutePath);
                return ProviderResponse(new
                {
                    status = scenario == "cancelled" ? 3 : 1,
                    status_text = scenario == "cancelled" ? "CANCELLED" : "ACTIVE",
                    token = scenario == "wrong token" ? "other" : token,
                    amount = scenario == "wrong agreement price" ? 7900 : 5500,
                    frequency = scenario == "wrong frequency" ? 6 : 3,
                    run_date = scenario == "missing date" ? null : "2027-01-25T00:00:00+02:00"
                });
            }

            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/rest/v1/rpc/apply_verified_payfast_renewal", uri.AbsolutePath);
            calls++;
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var root = json.RootElement;
            Assert.AreEqual("2027-01-25", root.GetProperty("p_run_date").GetString());
            Assert.AreEqual(candidate.subscription_id, root.GetProperty("p_subscription_id").GetGuid());
            Assert.AreEqual(candidate.failure_id, root.GetProperty("p_failure_id").GetGuid());
            Assert.AreEqual(candidate.provider_payment_id, root.GetProperty("p_payment_id").GetString());
            Assert.AreEqual(candidate.provider_transaction_id, root.GetProperty("p_transaction_id").GetString());
            Assert.AreEqual(token, root.GetProperty("p_token").GetString());
            Assert.AreEqual(55m, root.GetProperty("p_amount").GetDecimal());
            return JsonResponse("true");
        });

        await CreateService(handler).ReconcilePayFastRenewalsAsync();
        Assert.AreEqual(scenario == "verified" ? 1 : 0, calls);
        Assert.IsTrue(checks is 1 or 2);

        static HttpResponseMessage ProviderResponse(object response) =>
            JsonResponse(JsonSerializer.Serialize(new { code = 200, status = "success", data = new { response } }));
    }
}
