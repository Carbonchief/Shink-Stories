using System.Globalization;
using System.Text.Json;

namespace Shink.Services;

public sealed partial class PayFastCheckoutService
{
    // An ITN that failed validation is never a source of authority for a renewal.
    // Look up both the individual debit and the stored agreement under our merchant.
    internal async Task<DateOnly?> VerifyMonthlyRenewalAsync(
        string transactionId, string paymentId, string token, decimal amountZar, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.MerchantId) || string.IsNullOrWhiteSpace(_options.Passphrase) ||
            !Uri.TryCreate(_options.ApiBaseUrl, UriKind.Absolute, out var api) ||
            api.Scheme != Uri.UriSchemeHttps || api.Host != "api.payfast.co.za" ||
            string.IsNullOrEmpty(transactionId) || !transactionId.All(char.IsAsciiDigit) ||
            string.IsNullOrWhiteSpace(paymentId) || !Guid.TryParseExact(token, "D", out _) ||
            amountZar <= 0 || amountZar != decimal.Round(amountZar, 2))
        {
            return null;
        }

        var cents = amountZar * 100;
        var payment = await GetResponseAsync($"process/query/{transactionId}");
        if (TryReadString(payment, "status") != "COMPLETE" ||
            TryReadString(payment, "pf_payment_id") != transactionId ||
            TryReadString(payment, "m_payment_id") != paymentId ||
            !MatchesAmount(payment))
        {
            return null;
        }

        var agreement = await GetResponseAsync($"subscriptions/{token}/fetch");
        if (TryReadString(agreement, "token") != token ||
            TryReadString(agreement, "status") != "1" ||
            TryReadString(agreement, "status_text") != "ACTIVE" ||
            TryReadString(agreement, "frequency") != "3" ||
            !MatchesAmount(agreement) ||
            !DateTimeOffset.TryParseExact(TryReadString(agreement, "run_date"), "yyyy-MM-dd'T'HH:mm:sszzz",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var runDate))
        {
            return null;
        }

        return DateOnly.FromDateTime(runDate.ToOffset(TimeSpan.FromHours(2)).DateTime);

        bool MatchesAmount(JsonElement row) =>
            long.TryParse(TryReadString(row, "amount"), NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
            && amount == cents;

        async Task<JsonElement> GetResponseAsync(string path)
        {
            var endpoint = ShouldUseSandboxApi() ? path + "?testing=true" : path;
            using var request = CreateSignedApiRequest(HttpMethod.Get, new Uri(api, endpoint));
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = json.RootElement;
            return TryReadString(root, "status") == "success" &&
                   TryReadString(root, "code") == "200" &&
                   root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                   data.TryGetProperty("response", out var result)
                ? result.Clone() : default;
        }
    }
}
