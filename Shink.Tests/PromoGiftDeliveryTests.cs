using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class PromoGiftDeliveryTests
{
    private static readonly Guid GiftId = Guid.NewGuid();
    private static readonly Guid DocumentId = Guid.NewGuid();

    [TestMethod]
    public async Task BlankTemplate_DoesNotClaimOrSend()
    {
        var handler = new DeliveryHandler();
        await CreateService(handler, templateId: "").ProcessPendingAsync();
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task Gift_SendsOnlyThePublishedTemplateToTheRecipientAndCompletesTheLease()
    {
        var lease = Guid.NewGuid();
        var handler = new DeliveryHandler(Claim(lease), Response("""{"id":"provider-123"}"""), Response("true"));
        await CreateService(handler).ProcessPendingAsync();

        Assert.HasCount(3, handler.Requests);
        var claim = handler.Requests[0];
        Assert.AreEqual("claim_promo_gift_emails", claim.Action);
        Assert.AreEqual(5, claim.Body.GetProperty("p_limit").GetInt32());
        var send = handler.Requests[1];
        Assert.AreEqual("emails", send.Action);
        Assert.AreEqual($"promo-gift-{GiftId}", send.Key);
        CollectionAssert.AreEquivalent(new[] { "from", "to", "template" },
            send.Body.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.AreEqual("hello@example.com", send.Body.GetProperty("from").GetString());
        Assert.AreEqual("parent@example.com", send.Body.GetProperty("to").EnumerateArray().Single().GetString());
        var template = send.Body.GetProperty("template");
        Assert.AreEqual("gift-template", template.GetProperty("id").GetString());
        var variables = template.GetProperty("variables");
        Assert.AreEqual(3, variables.EnumerateObject().Count());
        Assert.AreEqual("Piet &amp; &lt;Jan&gt;", variables.GetProperty("GIFT_TITLE_HTML").GetString());
        Assert.AreEqual("Piet & <Jan>", variables.GetProperty("GIFT_TITLE_TEXT").GetString());
        Assert.AreEqual($"https://stories.example.com/media/resources/{DocumentId}?download=1",
            variables.GetProperty("DOWNLOAD_URL").GetString());

        var complete = handler.Requests[2];
        Assert.AreEqual("complete_promo_gift_email", complete.Action);
        Assert.AreEqual(GiftId, complete.Body.GetProperty("p_gift_id").GetGuid());
        Assert.AreEqual(lease, complete.Body.GetProperty("p_lease_id").GetGuid());
        Assert.AreEqual("provider-123", complete.Body.GetProperty("p_provider_id").GetString());
    }

    [TestMethod]
    public async Task CompletionUnavailable_NewLeaseReusesSameProviderKeyAndPayload()
    {
        var nextLease = Guid.NewGuid();
        var handler = new DeliveryHandler(
            Claim(Guid.NewGuid()), Response("""{"id":"accepted"}"""), Response("unavailable", 503),
            Claim(nextLease), Response("""{"id":"accepted"}"""), Response("true"),
            Response("[]"));

        await CreateService(handler).ProcessPendingAsync();
        await CreateService(handler).ProcessPendingAsync();
        await CreateService(handler).ProcessPendingAsync();

        Assert.HasCount(7, handler.Requests);
        Assert.AreEqual(handler.Requests[1].Key, handler.Requests[4].Key);
        Assert.AreEqual(handler.Requests[1].Body.GetRawText(), handler.Requests[4].Body.GetRawText());
        Assert.AreEqual(nextLease, handler.Requests[5].Body.GetProperty("p_lease_id").GetGuid());
        Assert.IsFalse(handler.Requests.Any(request => request.Action == "fail_promo_gift_email"));
    }

    [TestMethod]
    [DataRow(200, "{}", true, "resend_invalid_response")]
    [DataRow(200, """{"id":" "}""", true, "resend_invalid_response")]
    [DataRow(200, "malformed", true, "resend_invalid_response")]
    [DataRow(429, "throttled", true, "resend_http_429")]
    [DataRow(503, "unavailable", true, "resend_http_503")]
    [DataRow(422, "rejected parent@example.com", false, "resend_http_422")]
    [DataRow(0, "", true, "resend_transport")]
    public async Task UnconfirmedDelivery_RecordsOnlyAnErrorCodeAndRetryPolicy(
        int status, string body, bool retryable, string code)
    {
        var lease = Guid.NewGuid();
        var handler = new DeliveryHandler(Claim(lease), status == 0 ? null : Response(body, status), Response("true"));
        await CreateService(handler).ProcessPendingAsync();

        Assert.HasCount(3, handler.Requests);
        var failure = handler.Requests[2];
        Assert.AreEqual("fail_promo_gift_email", failure.Action);
        Assert.AreEqual(GiftId, failure.Body.GetProperty("p_gift_id").GetGuid());
        Assert.AreEqual(lease, failure.Body.GetProperty("p_lease_id").GetGuid());
        Assert.AreEqual(retryable, failure.Body.GetProperty("p_retryable").GetBoolean());
        Assert.AreEqual(code, failure.Body.GetProperty("p_error_code").GetString());
        Assert.AreEqual(4, failure.Body.EnumerateObject().Count());
    }

    [TestMethod]
    public async Task InvalidRecipient_DoesNotSendOrFallBackToAdmin()
    {
        var handler = new DeliveryHandler(Claim(Guid.NewGuid(), "a@example.com,b@example.com"), Response("true"));
        await CreateService(handler).ProcessPendingAsync();
        Assert.HasCount(2, handler.Requests);
        var failure = handler.Requests[1];
        Assert.AreEqual("fail_promo_gift_email", failure.Action);
        Assert.AreEqual("invalid_gift", failure.Body.GetProperty("p_error_code").GetString());
        Assert.IsFalse(failure.Body.GetProperty("p_retryable").GetBoolean());
    }

    private static PromoGiftDeliveryService CreateService(DeliveryHandler handler, string templateId = "gift-template") =>
        new(new HttpClient(handler),
            Options.Create(new SupabaseOptions { Url = "https://db.example.com", SecretKey = "service-test" }),
            Options.Create(new ResendOptions
            {
                ApiKey = "resend-test", FromEmail = "hello@example.com", ToEmail = "ops@example.com",
                Templates = new() { PromoGiftTemplateId = templateId }
            }),
            Options.Create(new SiteOptions { PublicBaseUrl = "https://stories.example.com" }),
            NullLogger<PromoGiftDeliveryService>.Instance);

    private static HttpResponseMessage Claim(Guid lease, string email = "parent@example.com") =>
        Response(JsonSerializer.Serialize(new[]
        {
            new
            {
                gift_id = GiftId, lease_id = lease, recipient_email = email,
                gift_title = "Piet & <Jan>", resource_document_id = DocumentId
            }
        }));

    private static HttpResponseMessage Response(string body, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class DeliveryHandler(params HttpResponseMessage?[] responses) : HttpMessageHandler
    {
        public List<(string Action, JsonElement Body, string? Key)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            var uri = request.RequestUri!;
            var isProvider = uri.Host == "api.resend.com";
            Assert.AreEqual(isProvider ? "Bearer resend-test" : "Bearer service-test", request.Headers.Authorization?.ToString());
            if (isProvider)
            {
                Assert.AreEqual("https://api.resend.com/emails", uri.AbsoluteUri);
                Assert.IsFalse(request.Headers.Contains("apikey"));
            }
            else
            {
                StringAssert.StartsWith(uri.AbsoluteUri, "https://db.example.com/rest/v1/rpc/");
                Assert.AreEqual("service-test", request.Headers.GetValues("apikey").Single());
            }
            var json = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add((uri.Segments[^1], JsonSerializer.Deserialize<JsonElement>(json),
                isProvider ? request.Headers.GetValues("Idempotency-Key").Single() : null));
            return responses[Requests.Count - 1] ?? throw new HttpRequestException("Lost response");
        }
    }
}
