using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Shink.Services;

// Keep only evidence used for ledger reconciliation, recovery and reporting.
// The provider request, signature validation and deduplication use the original payload.
internal static class PaystackEventReceipt
{
    internal static string Fingerprint(string authorization) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(authorization)));

    internal static object ForStorage(string provider, object payload) =>
        provider.Equals("paystack", StringComparison.OrdinalIgnoreCase) ? Create(payload) : payload;

    internal static Dictionary<string, object> Create(object payload)
    {
        var root = payload is JsonElement json ? json : JsonSerializer.SerializeToElement(payload);
        if (root.ValueKind != JsonValueKind.Object) return [];

        var receipt = Scalars(root, "event", "status", "reference", "amount", "currency", "paid_at", "created_at",
            "planSlug", "plan_slug", "tier_code", "email", "recovery_id", "previous_reference", "retry_reference",
            "retry_status", "trigger", "refund_amount_in_subunits");
        AddContext(root, receipt);
        if (!TryObject(root, "data", out var data)) return receipt;

        var details = Scalars(data, "id", "status", "reference", "amount", "currency", "domain", "paid", "paid_at",
            "paidAt", "created_at", "transaction_date", "subscription_code", "invoice_code", "next_payment_date");
        receipt["data"] = details;
        AddContext(data, details);
        AddAuthorization(data, details);
        if (TryObject(data, "subscription", out var subscription))
            details["subscription"] = Scalars(subscription, "subscription_code", "next_payment_date");
        if (TryObject(data, "plan", out var plan))
            details["plan"] = Scalars(plan, "plan_code", "name", "amount");
        if (TryObject(data, "transaction", out var transaction))
        {
            var payment = Scalars(transaction, "id", "reference", "status", "currency", "amount", "paid_at");
            AddAuthorization(transaction, payment);
            details["transaction"] = payment;
        }
        return receipt;
    }

    private static void AddContext(JsonElement element, Dictionary<string, object> receipt)
    {
        if (TryObject(element, "customer", out var customer))
            receipt["customer"] = Scalars(customer, "customer_code", "id", "email");
        if (TryObject(element, "metadata", out var metadata))
            receipt["metadata"] = Scalars(metadata, "source", "invoice_action", "transaction_type", "planSlug", "plan_slug", "tier_code");
    }

    private static void AddAuthorization(JsonElement element, Dictionary<string, object> receipt)
    {
        // The renewal conflict trigger and admin recovery reports need to compare
        // authorizations. Only the server's billing records need a reusable code.
        if (TryObject(element, "authorization", out var authorization) &&
            authorization.TryGetProperty("authorization_code", out var code) &&
            code.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(code.GetString()))
        {
            receipt["authorization"] = new { authorization_code = Fingerprint(code.GetString()!) };
        }
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement child) =>
        parent.TryGetProperty(name, out child) && child.ValueKind == JsonValueKind.Object;

    private static Dictionary<string, object> Scalars(JsonElement parent, params string[] names)
    {
        var fields = new Dictionary<string, object>();
        foreach (var name in names)
        {
            if (parent.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                fields[name] = value;
        }
        return fields;
    }
}
