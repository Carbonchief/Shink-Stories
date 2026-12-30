namespace Shink.Services;

public sealed record PaidAccessPeriod(Guid Account, DateTimeOffset Start, DateTimeOffset End);
public sealed record VisitorMembership(long Paid, long Other, long Unknown);

internal static class AdminSubscriptionAnalytics
{
    internal static DateTime Local(DateTimeOffset time) => time.ToOffset(TimeSpan.FromHours(2)).DateTime;

    internal static IReadOnlyDictionary<string, double[]> DailyRevenue(
        IEnumerable<AdminSalesRevenueDetailRecord> sales, IReadOnlyList<DateTime> days)
    {
        var result = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in sales.GroupBy(s => s.Provider, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key))
        {
            var daily = provider.GroupBy(s => Local(s.SoldAt).Date)
                .ToDictionary(g => g.Key, g => g.Sum(s => s.RevenueZar));
            result[provider.Key] = days.Select(day => (double)daily.GetValueOrDefault(day)).ToArray();
        }
        return result;
    }

    // Compare instants, not dates, so two overlapping plans count as one account.
    internal static int[] Counts(IEnumerable<PaidAccessPeriod> history, IReadOnlyList<DateTimeOffset> samples)
    {
        var changes = history.SelectMany(row => new[] { (At: row.Start, row.Account, Delta: 1),
            (At: row.End, row.Account, Delta: -1) }).OrderBy(change => change.At).ToArray();
        var active = new Dictionary<Guid, int>();
        var index = 0;
        return samples.Select(sample =>
        {
            while (index < changes.Length && changes[index].At <= sample)
            {
                var change = changes[index++];
                var count = active.GetValueOrDefault(change.Account) + change.Delta;
                if (count == 0) active.Remove(change.Account);
                else active[change.Account] = count;
            }
            return active.Count;
        }).ToArray();
    }

    internal static VisitorMembership Classify(long total, IEnumerable<(string Email, DateTimeOffset At)> visitors,
        IReadOnlyDictionary<Guid, string> accounts, IEnumerable<PaidAccessPeriod> history)
    {
        var lookup = accounts.ToLookup(a => a.Value, a => a.Key, StringComparer.OrdinalIgnoreCase);
        var windows = history.ToLookup(row => row.Account);
        long paid = 0, other = 0;
        foreach (var (email, at) in visitors)
        {
            var matches = lookup[email.Trim()];
            if (matches.Count() != 1) continue;
            if (windows[matches.Single()].Any(w => w.Start <= at && at < w.End)) paid++;
            else other++;
        }
        if (paid + other > total) throw new InvalidDataException("Visitor totals changed during refresh.");
        return new(paid, other, total - paid - other);
    }
}

public sealed partial class SupabaseAdminManagementService
{
    private static PaidAccessPeriod[] PaidHistory(IEnumerable<SubscriptionRow> subscriptions) =>
        subscriptions.Where(row => IsPaidSubscriberMembershipDetailEligible(row)
                && !string.IsNullOrWhiteSpace(row.TierCode)
                && row.Status is "active" or "cancelled"
                && (row.NextRenewalAt.HasValue || row.CancelledAt.HasValue))
            .Select(row => new PaidAccessPeriod(row.SubscriberId, row.SubscribedAt!.Value,
                row.CancelledAt is { } cancelled && (row.NextRenewalAt is null || cancelled < row.NextRenewalAt)
                    ? cancelled : row.NextRenewalAt!.Value))
            .Where(row => row.End > row.Start).ToArray();
}
