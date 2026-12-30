using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class AdminSubscriptionAnalyticsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void DailyRevenueUsesSastIncludesZeroDaysAndCombinesProviderCase()
    {
        static AdminSalesRevenueDetailRecord Sale(string provider, DateTimeOffset at, decimal amount) =>
            new(at, amount, "", "", "", provider, "", "", "", "");
        var series = AdminSubscriptionAnalytics.DailyRevenue(
            [Sale("Paystack", Start.AddTicks(-1), 10), Sale("paystack", Start, 8.5m),
             Sale("PayStack", Start, 1.25m), Sale("apple", Start, 42)],
            [new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), new DateTime(2026, 12, 3)]);
        Assert.AreEqual(2, series.Count);
        CollectionAssert.AreEqual(new double[] {10, 9.75, 0}, series["paystack"]);
        CollectionAssert.AreEqual(new double[] {0, 42, 0}, series["apple"]);
    }

    [TestMethod]
    public void SouthAfricanDayChangesAtTenUtc()
    {
        Assert.AreEqual(1, AdminSubscriptionAnalytics.Local(Start.AddTicks(-1)).Day);
        Assert.AreEqual(2, AdminSubscriptionAnalytics.Local(Start).Day);
    }

    [TestMethod]
    public void CountsOverlapsOnceAndHandlesExpiryAndResubscription()
    {
        var member = Guid.NewGuid();
        PaidAccessPeriod[] history = [
            new(member, Start, Start.AddDays(3)),
            new(member, Start.AddDays(1), Start.AddDays(2)),
            new(Guid.NewGuid(), Start.AddDays(2), Start.AddDays(3)),
            new(member, Start.AddDays(4), Start.AddDays(5))];
        var samples = Enumerable.Range(-1, 7).Select(i => Start.AddDays(i)).ToArray();
        CollectionAssert.AreEqual(new[] {0,1,1,2,0,1,0}, AdminSubscriptionAnalytics.Counts(history, samples));
    }

    [TestMethod]
    public void VisitorSplitKeepsAnonymousAndUnmatchedSeparateFromKnownFree()
    {
        var account = Guid.NewGuid();
        var result = AdminSubscriptionAnalytics.Classify(5,
            [("MEMBER@test.com", Start), ("other@test.com", Start), ("missing@test.com", Start)],
            new Dictionary<Guid,string> { [account] = "member@test.com", [Guid.NewGuid()] = "other@test.com" },
            [new(account, Start, Start.AddDays(2))]);
        Assert.AreEqual(new VisitorMembership(1, 1, 3), result);
    }
}
