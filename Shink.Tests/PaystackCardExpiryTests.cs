using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class PaystackCardExpiryTests
{
    [TestMethod]
    [DataRow("""{"exp_month":"12","exp_year":"2026"}""", "2026-12-31T22:00:00Z")]
    [DataRow("""{"exp_month":2,"exp_year":2028}""", "2028-02-29T22:00:00Z")]
    [DataRow("""{"exp_month":"09","exp_year":"2027"}""", "2027-10-01T00:00:00+02:00")]
    public async Task CardIsUsableThroughLastDayOfMonthInSouthAfrica(string expiry, string boundary)
    {
        var result = await LookupAsync(expiry);
        var expiredAt = DateTimeOffset.Parse(boundary, CultureInfo.InvariantCulture);

        Assert.IsFalse(result.IsCardExpired(expiredAt.AddTicks(-1)));
        Assert.IsTrue(result.CanUseSavedCardAt(expiredAt.AddTicks(-1)));
        Assert.IsTrue(result.IsCardExpired(expiredAt));
        Assert.IsFalse(result.CanUseSavedCardAt(expiredAt));
    }

    [TestMethod]
    [DataRow("""{"exp_month":1}""")]
    [DataRow("""{"exp_year":"2027"}""")]
    [DataRow("""{"exp_month":0,"exp_year":2027}""")]
    [DataRow("""{"exp_month":13,"exp_year":2027}""")]
    [DataRow("""{"exp_month":"03","exp_year":"27"}""")]
    [DataRow("""{"exp_month":true,"exp_year":2027}""")]
    [DataRow("""{"exp_month":null,"exp_year":null}""")]
    public async Task MalformedExpiryBlocksNewChargeWithoutClaimingCardHasExpired(string expiry)
    {
        var result = await LookupAsync(expiry);
        var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.IsFalse(result.IsCardExpired(now));
        Assert.IsFalse(result.CanUseSavedCardAt(now));
    }

    [TestMethod]
    [DataRow(true, "AUTH_test", true)]
    [DataRow(false, "AUTH_test", false)]
    [DataRow(true, " ", false)]
    public async Task AbsentExpiryPreservesReusableAuthorizationRules(bool reusable, string code, bool allowed)
    {
        var result = await LookupAsync("{}", reusable, code);
        var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.AreEqual(allowed, result.HasReusableCard);
        Assert.IsFalse(result.IsCardExpired(now));
        Assert.AreEqual(allowed, result.CanUseSavedCardAt(now));
    }

    private static async Task<PaystackSubscriptionLookupResult> LookupAsync(
        string expiry, bool reusable = true, string code = "AUTH_test")
    {
        var authorization = JsonNode.Parse(expiry)!.AsObject();
        authorization["authorization_code"] = code;
        authorization["reusable"] = reusable;
        using var client = new HttpClient(new SubscriptionHandler(authorization));
        var service = new PaystackCheckoutService(client, Options.Create(new PaystackOptions { SecretKey = "test" }));
        var result = await service.GetSubscriptionAsync("SUB_test");
        Assert.IsTrue(result.IsSuccess);
        return result;
    }

    private sealed class SubscriptionHandler(JsonObject authorization) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("/subscription/SUB_test", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { status = true, data = new { authorization } })
            });
        }
    }
}
