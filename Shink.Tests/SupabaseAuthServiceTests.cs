using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class SupabaseAuthServiceTests
{
    [TestMethod]
    [DataRow(504, "auth_unavailable")]
    [DataRow(429, "rate_limited")]
    [DataRow(400, "invalid_credentials")]
    public async Task SignIn_OnlyCredentialRejectionChecksLegacyPasswords(int status, string reason)
    {
        var legacy = new EmptyWordPressMigrationService();
        using var client = new HttpClient(new RecordingHandler(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("""{"error_code":"invalid_credentials"}""")
        }));

        var result = await CreateService(client, wordPressMigrationService: legacy)
            .SignInWithPasswordAsync("listener@example.com", "test-password");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(reason, result.DiagnosticReason);
        Assert.AreEqual(status == 400 ? 1 : 0, legacy.LookupCount);
    }

    [TestMethod]
    public async Task SignIn_ProviderTimeoutReturnsRetryableFailure()
    {
        var legacy = new EmptyWordPressMigrationService();
        using var client = new HttpClient(new RecordingHandler(_ => throw new TaskCanceledException()));
        var result = await CreateService(client, wordPressMigrationService: legacy)
            .SignInWithPasswordAsync("listener@example.com", "test-password");
        Assert.AreEqual("auth_unavailable", result.DiagnosticReason);
        Assert.AreEqual(0, legacy.LookupCount);
    }

    [TestMethod]
    [DataRow(400, """{"error_code":"invalid_credentials","msg":"Invalid login credentials"}""", "invalid_credentials")]
    [DataRow(400, """{"error_code":"email_not_confirmed","msg":"Email not confirmed"}""", "email_not_confirmed")]
    [DataRow(400, """{"error_code":"private-token","msg":"Request rejected"}""", "auth_rejected")]
    [DataRow(429, """{"msg":"Too many requests"}""", "rate_limited")]
    [DataRow(503, """{"msg":"Service unavailable"}""", "auth_unavailable")]
    public async Task SignInWithPasswordAsync_ProviderRejection_RetainsSafeDiagnosticReason(int status, string body, string expectedReason)
    {
        using var client = new HttpClient(new RecordingHandler(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));

        var result = await CreateService(client).SignInWithPasswordAsync("test@example.com", "test-password");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(expectedReason, result.DiagnosticReason);
        Assert.IsNotNull(result.ErrorMessage);
        if (expectedReason == "invalid_credentials")
            Assert.AreEqual("Ongeldige e-pos of wagwoord. Probeer asseblief weer.", result.ErrorMessage);
    }

    [TestMethod]
    public async Task SignInWithPasswordAsync_ConnectionFailure_ReturnsUnavailableReason()
    {
        using var client = new HttpClient(new RecordingHandler(_ => throw new HttpRequestException("connection failed")));

        var result = await CreateService(client).SignInWithPasswordAsync("test@example.com", "test-password");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("auth_unavailable", result.DiagnosticReason);
    }

    [TestMethod]
    public async Task SendPasswordResetEmailAsync_MigratesImportedWordPressUserBeforeSendingRecoveryEmail()
    {
        var requestBodies = new List<string>();
        var requestUris = new List<string>();
        var migrationService = new ImportedWordPressMigrationService(new WordPressImportedUser(
            2451,
            "irmadutoitza@outlook.com",
            "$wp$2y$10$hash",
            "wp_bcrypt",
            "Irma",
            "du Toit",
            "Irma du Toit",
            "0821234567",
            DateTimeOffset.Parse("2023-07-24T17:41:38+00:00"),
            DateTimeOffset.Parse("2026-04-15T12:59:59+00:00"),
            null,
            null,
            null));
        var handler = new RecordingHandler(request =>
        {
            requestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
            requestBodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty);

            if (request.RequestUri?.AbsolutePath == "/auth/v1/admin/users")
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.AreEqual("secret-key", request.Headers.Authorization?.Parameter);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"email":"irmadutoitza@outlook.com"}""", Encoding.UTF8, "application/json")
                };
            }

            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://example.supabase.co/auth/v1/recover", request.RequestUri?.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient, secretKey: "secret-key", wordPressMigrationService: migrationService);

        var result = await service.SendPasswordResetEmailAsync(
            "irmadutoitza@outlook.com",
            "https://www.schink.co.za/herstel-wagwoord");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        CollectionAssert.AreEqual(
            new[]
            {
                "https://example.supabase.co/auth/v1/admin/users",
                "https://example.supabase.co/auth/v1/recover"
            },
            requestUris);
        StringAssert.Contains(requestBodies[0], "\"email\":\"irmadutoitza@outlook.com\"");
        StringAssert.Contains(requestBodies[0], "\"email_confirm\":true");
        StringAssert.Contains(requestBodies[0], "\"firstName\":\"Irma\"");
        StringAssert.Contains(requestBodies[0], "\"lastName\":\"du Toit\"");
        StringAssert.Contains(requestBodies[0], "\"displayName\":\"Irma du Toit\"");
        StringAssert.Contains(requestBodies[1], "\"email\":\"irmadutoitza@outlook.com\"");
        StringAssert.Contains(requestBodies[1], "\"redirect_to\":\"https://www.schink.co.za/herstel-wagwoord\"");
        CollectionAssert.AreEqual(new[] { 2451L }, migrationService.MarkedPasswordMigratedUserIds);
    }

    [TestMethod]
    public async Task GeneratePasswordRecoveryLinkAsync_UsesSupabaseAdminGenerateLinkWithoutSendingItsOwnEmail()
    {
        string? requestBody = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://example.supabase.co/auth/v1/admin/generate_link", request.RequestUri?.ToString());
            Assert.AreEqual("secret-key", request.Headers.Authorization?.Parameter);
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"action_link":"https://example.supabase.co/auth/v1/verify?token=one-time&type=recovery"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient, secretKey: "secret-key");

        var result = await service.GeneratePasswordRecoveryLinkAsync(
            "juffrou@example.com",
            "https://www.schink.co.za/herstel-wagwoord");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        StringAssert.Contains(result.ActionLink!, "type=recovery");
        StringAssert.Contains(requestBody!, "\"type\":\"recovery\"");
        StringAssert.Contains(requestBody!, "\"email\":\"juffrou@example.com\"");
        StringAssert.Contains(requestBody!, "\"redirect_to\":\"https://www.schink.co.za/herstel-wagwoord\"");
    }

    [TestMethod]
    public async Task ExchangeRecoveryTokenHashAsync_PostsVerifyRequestAndReturnsSession()
    {
        string? requestBody = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://example.supabase.co/auth/v1/verify", request.RequestUri?.ToString());
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "access_token": "access-token",
                      "refresh_token": "refresh-token",
                      "user": { "email": "ouer@example.com" }
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ExchangeRecoveryTokenHashAsync("token-hash");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("access-token", result.AccessToken);
        Assert.AreEqual("refresh-token", result.RefreshToken);
        Assert.AreEqual("ouer@example.com", result.UserEmail);
        StringAssert.Contains(requestBody!, "\"type\":\"recovery\"");
        StringAssert.Contains(requestBody!, "\"token_hash\":\"token-hash\"");
    }

    [TestMethod]
    [DataRow("apple", false)]
    [DataRow("google", false)]
    [DataRow("google", true)]
    public async Task OAuthStart_UsesSelectedProviderAndCorrectPkceChallenge(string provider, bool implicitFlow)
    {
        using var httpClient = new HttpClient();
        var service = CreateService(httpClient);
        const string callback = "https://www.schink.co.za/auth/callback";
        var result = provider == "apple"
            ? await service.StartAppleSignInAsync(callback)
            : await service.StartGoogleSignInAsync(callback, implicitFlow);

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(result.RedirectUri!.Query);
        Assert.AreEqual(provider, query["provider"].ToString());
        Assert.AreEqual(callback, query["redirect_to"].ToString());
        if (implicitFlow)
        {
            Assert.IsFalse(query.ContainsKey("code_challenge"));
            return;
        }

        Assert.IsFalse(string.IsNullOrWhiteSpace(result.CodeVerifier));
        var expectedChallenge = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(result.CodeVerifier!)));
        Assert.AreEqual(expectedChallenge, query["code_challenge"].ToString());
        Assert.AreEqual("s256", query["code_challenge_method"].ToString().ToLowerInvariant());
    }

    [TestMethod]
    [DataRow("", "verifier")]
    [DataRow("code", "")]
    public async Task ExchangeAppleAuthCodeAsync_RejectsMissingCodeOrVerifier(string code, string verifier)
    {
        using var httpClient = new HttpClient();
        var result = await CreateService(httpClient).ExchangeAppleAuthCodeAsync(code, verifier);
        Assert.IsFalse(result.IsSuccess);
        StringAssert.Contains(result.ErrorMessage!, "Apple-aanmelding");
    }

    [TestMethod]
    public async Task ExchangeAppleAuthCodeAsync_SendsPkceVerifierAndReadsAppleRelayProfile()
    {
        var portProbe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        using var listener = new HttpListener();
        var baseUrl = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(baseUrl);
        listener.Start();
        var requestTask = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                Assert.AreEqual("POST", context.Request.HttpMethod);
                Assert.AreEqual("/auth/v1/token", context.Request.Url!.AbsolutePath);
                Assert.AreEqual("pkce", context.Request.QueryString["grant_type"]);
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync();
                using var json = System.Text.Json.JsonDocument.Parse(body);
                Assert.AreEqual("apple-code", json.RootElement.GetProperty("auth_code").GetString());
                Assert.AreEqual("browser-verifier", json.RootElement.GetProperty("code_verifier").GetString());
                var bytes = Encoding.UTF8.GetBytes("""
                    {"access_token":"access-token","refresh_token":"refresh-token","expires_in":3600,
                     "token_type":"bearer","user":{"id":"12345678-1234-1234-1234-123456789012",
                     "email":"parent@privaterelay.appleid.com","user_metadata":{"full_name":"Apple Parent"}}}
                    """);
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes);
            }
            finally
            {
                context.Response.Close();
            }
        });
        using var httpClient = new HttpClient();
        var service = new SupabaseAuthService(httpClient,
            Options.Create(new SupabaseOptions { Url = baseUrl.TrimEnd('/'), PublishableKey = "publishable-key" }),
            new EmptyWordPressMigrationService(), new WordPressPasswordVerifier(),
            NullLogger<SupabaseAuthService>.Instance);
        var result = await service.ExchangeAppleAuthCodeAsync("apple-code", "browser-verifier").WaitAsync(TimeSpan.FromSeconds(15));
        await requestTask;
        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("parent@privaterelay.appleid.com", result.UserEmail);
        Assert.AreEqual("Apple Parent", result.DisplayName);
    }

    [TestMethod]
    public async Task ExchangeAppleIdentityTokenAsync_PostsNativeIdTokenWithRawNonceAndReturnsUserEmail()
    {
        string? requestBody = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://example.supabase.co/auth/v1/token?grant_type=id_token", request.RequestUri?.ToString());
            Assert.AreEqual("publishable-key", request.Headers.Authorization?.Parameter);
            Assert.AreEqual("publishable-key", request.Headers.GetValues("apikey").Single());
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"access_token":"access-token","refresh_token":"refresh-token","user":{"email":"apple-relay@example.com"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ExchangeAppleIdentityTokenAsync(
            "apple-identity-token",
            "raw-nonce");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("apple-relay@example.com", result.UserEmail);
        StringAssert.Contains(requestBody!, "\"provider\":\"apple\"");
        StringAssert.Contains(requestBody!, "\"id_token\":\"apple-identity-token\"");
        StringAssert.Contains(requestBody!, "\"nonce\":\"raw-nonce\"");
    }

    [TestMethod]
    public async Task SignInWithPasswordAsync_TranslatesEmailNotConfirmedMessage()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"msg":"Email not confirmed"}""", Encoding.UTF8, "application/json")
            });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.SignInWithPasswordAsync("ouer@example.com", "password123");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(
            "Jou e-posadres is nog nie bevestig nie. Bevestig asseblief jou e-posadres en probeer weer.",
            result.ErrorMessage);
    }

    [TestMethod]
    public async Task SignUpWithPasswordAsync_WhenServiceRoleConfigured_CreatesConfirmedUser()
    {
        string? requestBody = null;
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://example.supabase.co/auth/v1/admin/users", request.RequestUri?.ToString());
            Assert.AreEqual("secret-key", request.Headers.Authorization?.Parameter);
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "email": "ouer@example.com"
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient, secretKey: "secret-key");

        var result = await service.SignUpWithPasswordAsync(
            "ouer@example.com",
            "password123",
            new SignUpProfileData("Ouer", "Een", "Ouer Een", "0821234567"));

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("ouer@example.com", result.UserEmail);
        StringAssert.Contains(requestBody!, "\"email_confirm\":true");
        StringAssert.Contains(requestBody!, "\"email\":\"ouer@example.com\"");
        StringAssert.Contains(requestBody!, "\"firstName\":\"Ouer\"");
    }

    [TestMethod]
    public async Task ForceUpdatePasswordByEmailAsync_FindsUserByEmailAndUpdatesPasswordWithServiceRole()
    {
        var requestUris = new List<string>();
        var requestBodies = new List<string>();
        var handler = new RecordingHandler(request =>
        {
            requestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
            Assert.AreEqual("secret-key", request.Headers.Authorization?.Parameter);

            if (request.RequestUri?.AbsolutePath == "/auth/v1/admin/users")
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        {
                          "users": [
                            { "id": "11111111-1111-1111-1111-111111111111", "email": "other@example.com" },
                            { "id": "22222222-2222-2222-2222-222222222222", "email": "ouer@example.com" }
                          ]
                        }
                        """,
                        Encoding.UTF8,
                        "application/json")
                };
            }

            Assert.AreEqual(HttpMethod.Put, request.Method);
            Assert.AreEqual("/auth/v1/admin/users/22222222-2222-2222-2222-222222222222", request.RequestUri?.AbsolutePath);
            requestBodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"email":"ouer@example.com"}""", Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient, secretKey: "secret-key");

        var result = await service.ForceUpdatePasswordByEmailAsync("ouer@example.com", "NewPassword123!");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("ouer@example.com", result.UserEmail);
        CollectionAssert.AreEqual(
            new[]
            {
                "https://example.supabase.co/auth/v1/admin/users?page=1&per_page=1000&filter=ouer%40example.com",
                "https://example.supabase.co/auth/v1/admin/users/22222222-2222-2222-2222-222222222222"
            },
            requestUris);
        StringAssert.Contains(requestBodies[0], "\"password\":\"NewPassword123!\"");
    }

    [TestMethod]
    public async Task ChangePasswordAsync_ReauthenticatesCurrentPasswordBeforeUpdatingPassword()
    {
        var requestUris = new List<string>();
        var requestBodies = new List<string>();
        var handler = new RecordingHandler(request =>
        {
            requestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
            requestBodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty);

            if (request.RequestUri?.AbsolutePath == "/auth/v1/token")
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.AreEqual("publishable-key", request.Headers.Authorization?.Parameter);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        {
                          "access_token": "fresh-access-token",
                          "refresh_token": "fresh-refresh-token",
                          "user": { "email": "ouer@example.com" }
                        }
                        """,
                        Encoding.UTF8,
                        "application/json")
                };
            }

            Assert.AreEqual(HttpMethod.Put, request.Method);
            Assert.AreEqual("/auth/v1/user", request.RequestUri?.AbsolutePath);
            Assert.AreEqual("fresh-access-token", request.Headers.Authorization?.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"email":"ouer@example.com"}""", Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ChangePasswordAsync(
            "ouer@example.com",
            "CurrentPassword123!",
            "NewPassword123!");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual("ouer@example.com", result.UserEmail);
        CollectionAssert.AreEqual(
            new[]
            {
                "https://example.supabase.co/auth/v1/token?grant_type=password",
                "https://example.supabase.co/auth/v1/user"
            },
            requestUris);
        StringAssert.Contains(requestBodies[0], "\"email\":\"ouer@example.com\"");
        StringAssert.Contains(requestBodies[0], "\"password\":\"CurrentPassword123!\"");
        StringAssert.Contains(requestBodies[1], "\"password\":\"NewPassword123!\"");
    }

    [TestMethod]
    public async Task ChangePasswordAsync_RejectsReusingCurrentPasswordWithoutCallingSupabase()
    {
        var handler = new RecordingHandler(_ => throw new AssertFailedException("Supabase should not be called for invalid input."));
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ChangePasswordAsync(
            "ouer@example.com",
            "SamePassword123!",
            "SamePassword123!");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(
            "Kies asseblief 'n nuwe wagwoord wat van jou huidige wagwoord verskil.",
            result.ErrorMessage);
    }

    [TestMethod]
    public async Task ChangePasswordAsync_DoesNotUpdateWhenCurrentPasswordIsRejected()
    {
        var requestCount = 0;
        var handler = new RecordingHandler(request =>
        {
            requestCount++;
            Assert.AreEqual("/auth/v1/token", request.RequestUri?.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"msg":"Invalid login credentials"}""", Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ChangePasswordAsync(
            "ouer@example.com",
            "WrongPassword123!",
            "NewPassword123!");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(1, requestCount);
        Assert.AreEqual("Ongeldige e-pos of wagwoord. Probeer asseblief weer.", result.ErrorMessage);
    }

    [TestMethod]
    public async Task DeleteUserAsync_DeletesTheMatchingSupabaseAuthUser()
    {
        var requests = new List<(HttpMethod Method, string Uri)>();
        var handler = new RecordingHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri?.ToString() ?? string.Empty));
            Assert.AreEqual("secret-key", request.Headers.Authorization?.Parameter);

            if (request.Method == HttpMethod.Get)
            {
                if (!request.RequestUri!.Query.Contains("filter=ouer%40example.com", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("""{"msg":"Database error finding users"}""")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"users":[{"id":"11111111-1111-1111-1111-111111111111","email":"ouer@example.com"}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            Assert.AreEqual(HttpMethod.Delete, request.Method);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var httpClient = new HttpClient(handler);
        var service = CreateService(httpClient, secretKey: "secret-key");

        var result = await service.DeleteUserAsync("OUER@example.com");

        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        Assert.AreEqual(2, requests.Count);
        StringAssert.Contains(requests[0].Uri, "/auth/v1/admin/users?page=1&per_page=1000");
        Assert.AreEqual(
            "https://example.supabase.co/auth/v1/admin/users/11111111-1111-1111-1111-111111111111",
            requests[1].Uri);
    }

    [TestMethod]
    public async Task DeleteUserAsync_DoesNotDeletePartialEmailMatches()
    {
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method, "A partial match must never be deleted.");
            StringAssert.Contains(request.RequestUri!.Query, "filter=ouer%2Bdemo%40example.com");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"users":[{"id":"11111111-1111-1111-1111-111111111111","email":"other-ouer+demo@example.com"}]}""",
                    Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        var result = await CreateService(httpClient, secretKey: "secret-key")
            .DeleteUserAsync("OUER+demo@example.com");

        Assert.IsTrue(result.IsSuccess, "An absent exact account is already deleted.");
    }

    [TestMethod]
    public async Task DeleteUserAsync_LookupFailureDoesNotDeleteOrReportSuccess()
    {
        var handler = new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"msg":"Database error finding users"}""")
            };
        });
        using var httpClient = new HttpClient(handler);
        var result = await CreateService(httpClient, secretKey: "secret-key")
            .DeleteUserAsync("ouer@example.com");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("Database error finding users", result.ErrorMessage);
    }

    private static SupabaseAuthService CreateService(
        HttpClient httpClient,
        string secretKey = "",
        IWordPressMigrationService? wordPressMigrationService = null) =>
        new(
            httpClient,
            Options.Create(new SupabaseOptions
            {
                Url = "https://example.supabase.co/",
                PublishableKey = "publishable-key",
                SecretKey = secretKey
            }),
            wordPressMigrationService ?? new EmptyWordPressMigrationService(),
            new WordPressPasswordVerifier(),
            NullLogger<SupabaseAuthService>.Instance);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }

    private sealed class EmptyWordPressMigrationService : IWordPressMigrationService
    {
        public Task<WordPressSyncResult> SyncAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WordPressSyncResult(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []));

        public Task<bool> SyncImportedUserProfileAndAccessAsync(string? email, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public int LookupCount { get; private set; }

        public Task<WordPressImportedUser?> GetImportedUserByEmailAsync(string? email, CancellationToken cancellationToken = default)
        {
            LookupCount++;
            return Task.FromResult<WordPressImportedUser?>(null);
        }

        public Task MarkPasswordMigratedAsync(long wordpressUserId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class ImportedWordPressMigrationService(WordPressImportedUser importedUser) : IWordPressMigrationService
    {
        public List<long> MarkedPasswordMigratedUserIds { get; } = [];

        public Task<WordPressSyncResult> SyncAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WordPressSyncResult(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []));

        public Task<bool> SyncImportedUserProfileAndAccessAsync(string? email, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<WordPressImportedUser?> GetImportedUserByEmailAsync(string? email, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Equals(email, importedUser.Email, StringComparison.OrdinalIgnoreCase)
                ? importedUser
                : null);

        public Task MarkPasswordMigratedAsync(long wordpressUserId, CancellationToken cancellationToken = default)
        {
            MarkedPasswordMigratedUserIds.Add(wordpressUserId);
            return Task.CompletedTask;
        }
    }
}
