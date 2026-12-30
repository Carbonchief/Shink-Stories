using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Shink.Services;

public sealed class PromoGiftDeliveryService(
    HttpClient client,
    IOptions<SupabaseOptions> supabaseOptions,
    IOptions<ResendOptions> resendOptions,
    IOptions<SiteOptions> siteOptions,
    ILogger<PromoGiftDeliveryService> logger)
{
    private readonly SupabaseOptions _supabase = supabaseOptions.Value;
    private readonly ResendOptions _resend = resendOptions.Value;
    private readonly SiteOptions _site = siteOptions.Value;

    public async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_resend.Templates.PromoGiftTemplateId) ||
            string.IsNullOrWhiteSpace(_resend.ApiKey) ||
            string.IsNullOrWhiteSpace(_resend.FromEmail) ||
            string.IsNullOrWhiteSpace(_supabase.SecretKey) ||
            !Uri.TryCreate(_supabase.Url, UriKind.Absolute, out var baseUri) ||
            !Uri.TryCreate(_site.PublicBaseUrl, UriKind.Absolute, out var siteUri) ||
            siteUri.Scheme is not ("https" or "http"))
        {
            return;
        }

        var claims = await RpcAsync<GiftClaim[]>(baseUri, "claim_promo_gift_emails", new { p_limit = 5 }, cancellationToken);
        foreach (var gift in claims)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await SendAsync(gift, cancellationToken);
            try
            {
                var recorded = result.ProviderId is not null
                    ? await RpcAsync<bool>(baseUri, "complete_promo_gift_email", new
                    {
                        p_gift_id = gift.GiftId, p_lease_id = gift.LeaseId, p_provider_id = result.ProviderId
                    }, cancellationToken)
                    : await RpcAsync<bool>(baseUri, "fail_promo_gift_email", new
                    {
                        p_gift_id = gift.GiftId, p_lease_id = gift.LeaseId,
                        p_retryable = result.Retryable, p_error_code = result.ErrorCode
                    }, cancellationToken);
                if (!recorded)
                {
                    logger.LogWarning("Promo gift delivery result was rejected for a stale lease.");
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                exception is HttpRequestException or OperationCanceledException or JsonException)
            {
                // A successful send may already be recorded. Let the lease expire rather than mark it failed.
                logger.LogWarning("Could not record promo gift delivery ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

    private async Task<SendResult> SendAsync(GiftClaim gift, CancellationToken cancellationToken)
    {
        if (gift.GiftId == Guid.Empty || gift.LeaseId == Guid.Empty || gift.ResourceDocumentId == Guid.Empty ||
            string.IsNullOrWhiteSpace(gift.GiftTitle) ||
            !MailAddress.TryCreate(gift.RecipientEmail, out var recipient) || recipient.Address != gift.RecipientEmail)
        {
            return new(ErrorCode: "invalid_gift");
        }

        // Only use the persisted gift snapshot. A new lease must produce the same Resend request.
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
        {
            Content = JsonContent.Create(new
            {
                from = _resend.FromEmail,
                to = new[] { gift.RecipientEmail },
                template = new
                {
                    id = _resend.Templates.PromoGiftTemplateId,
                    variables = new Dictionary<string, string>
                    {
                        ["GIFT_TITLE_HTML"] = HtmlEncoder.Default.Encode(gift.GiftTitle),
                        ["GIFT_TITLE_TEXT"] = gift.GiftTitle,
                        ["DOWNLOAD_URL"] = PromoGiftDownload.GetUrl(_site, gift.ResourceDocumentId)
                    }
                }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _resend.ApiKey);
        request.Headers.Add("Idempotency-Key", $"promo-gift-{gift.GiftId}");

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                return new(ErrorCode: $"resend_http_{status}", Retryable: status is 408 or 409 or 429 or >= 500);
            }

            var receipt = await response.Content.ReadFromJsonAsync<ResendReceipt>(cancellationToken);
            if (!string.IsNullOrWhiteSpace(receipt?.Id))
            {
                return new(ProviderId: receipt.Id);
            }
        }
        catch (JsonException)
        {
            // A malformed success response is ambiguous, so retry with the same key.
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or OperationCanceledException)
        {
            return new(ErrorCode: "resend_transport", Retryable: true);
        }
        return new(ErrorCode: "resend_invalid_response", Retryable: true);
    }

    private async Task<T> RpcAsync<T>(Uri baseUri, string function, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, $"rest/v1/rpc/{function}"))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("apikey", _supabase.SecretKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _supabase.SecretKey);
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new JsonException();
    }

    private sealed record GiftClaim(
        [property: JsonPropertyName("gift_id")] Guid GiftId,
        [property: JsonPropertyName("lease_id")] Guid LeaseId,
        [property: JsonPropertyName("recipient_email")] string RecipientEmail,
        [property: JsonPropertyName("gift_title")] string GiftTitle,
        [property: JsonPropertyName("resource_document_id")] Guid ResourceDocumentId);

    private sealed record ResendReceipt(string? Id);
    private sealed record SendResult(string? ProviderId = null, string? ErrorCode = null, bool Retryable = false);
}
