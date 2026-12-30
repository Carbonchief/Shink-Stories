using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class SessionStorageTests
{
    [TestMethod]
    [DataRow(false, 14)]
    [DataRow(true, 30)]
    public async Task SessionCanBeIssuedValidatedAndRevokedWithoutStoringDeviceDetails(bool browser, int days)
    {
        const string email = "member@example.invalid";
        using var http = new HttpClient(new SessionHandler());
        var ledger = ListenerTestServices.Stub<ISubscriptionLedgerService>((name, _) =>
            name == nameof(ISubscriptionLedgerService.GetActiveTierCodesAsync)
                ? Task.FromResult<IReadOnlyList<string>>([]) : throw new InvalidOperationException(name));
        var service = new SupabaseAuthSessionService(http,
            Options.Create(new SupabaseOptions { Url = "https://db.example.invalid", SecretKey = "server-only" }),
            Options.Create(new AuthSessionOptions()), ledger, NullLogger<SupabaseAuthSessionService>.Instance);
        var issued = await service.IssueSessionAsync(email, browser);
        Assert.IsTrue(issued.IsSuccess);
        Assert.AreEqual(days, issued.SessionLifetimeDays);
        Assert.AreEqual(AuthSessionValidationState.Active, await service.ValidateSessionAsync(email, issued.SessionId, null));
        await service.RevokeSessionAsync(email, issued.SessionId);
        Assert.AreEqual(AuthSessionValidationState.Inactive, await service.ValidateSessionAsync(email, issued.SessionId, null));
    }

    private sealed class SessionHandler : HttpMessageHandler
    {
        private Guid? active;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual("/rest/v1/auth_sessions", request.RequestUri!.AbsolutePath);
            Assert.AreEqual("server-only", request.Headers.GetValues("apikey").Single());
            if (request.Method == HttpMethod.Post)
            {
                var row = (await request.Content!.ReadFromJsonAsync<JsonElement>(token))[0];
                CollectionAssert.AreEquivalent(new[] { "email", "session_id", "expires_at" },
                    row.EnumerateObject().Select(p => p.Name).ToArray());
                active = row.GetProperty("session_id").GetGuid();
                return new(HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Patch)
            {
                StringAssert.Contains(request.RequestUri.Query, active!.Value.ToString());
                active = null;
                return new(HttpStatusCode.NoContent);
            }
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(active is null ? [] : new[] { new { session_id = active } })
            };
        }
    }
}
