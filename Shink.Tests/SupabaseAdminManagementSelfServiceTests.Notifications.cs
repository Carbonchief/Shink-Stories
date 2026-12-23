using System.Text.Json;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    public void ManualNotifications_UseSouthAfricanTimeAndNeverFallBackToImmediateForInvalidInput()
    {
        var timing = new AdminNotificationSchedule { Later = true };
        Assert.IsFalse(timing.TryGetScheduledFor(out _));
        timing.LocalTime = "2020-01-01T12:00";
        Assert.IsFalse(timing.TryGetScheduledFor(out _));
        timing.LocalTime = "2099-06-12T16:45";
        Assert.IsTrue(timing.TryGetScheduledFor(out var scheduled));
        Assert.AreEqual(new DateTimeOffset(2099, 6, 12, 14, 45, 0, TimeSpan.Zero), scheduled);
        timing.Later = false;
        Assert.IsTrue(timing.TryGetScheduledFor(out scheduled));
        Assert.IsNull(scheduled);
    }

    [TestMethod]
    public void ManualNotifications_EditPrefillsSouthAfricanTimeAcrossMidnightAndRequiresFutureSchedule()
    {
        var utc = new DateTimeOffset(2099, 6, 12, 23, 45, 0, TimeSpan.Zero);
        var schedule = AdminNotificationSchedule.ForEdit(utc);
        Assert.AreEqual("2099-06-13T01:45", schedule.LocalTime);
        Assert.IsTrue(schedule.TryGetScheduledFor(out var original));
        Assert.AreEqual(utc, original);
        schedule.LocalTime = "2099-07-01T17:35";
        Assert.IsTrue(schedule.TryGetScheduledFor(out var changed));
        Assert.AreEqual(new DateTimeOffset(2099, 7, 1, 15, 35, 0, TimeSpan.Zero), changed);
        schedule.LocalTime = "";
        Assert.IsFalse(schedule.TryGetScheduledFor(out _));
        schedule.Later = false;
        Assert.IsFalse(schedule.TryGetScheduledFor(out _));
    }

    [TestMethod]
    public async Task ManualNotifications_EnforceAdminAccessForSendingListingEditingAndDeletion()
    {
        var admin = CreateService(new RecordingHandler(request =>
        {
            Assert.IsTrue(IsSupabaseGet(request, "/rest/v1/admin_users"));
            return JsonResponse("[]");
        }));
        var notification = new AdminNotificationRequest(Guid.NewGuid(), AdminNotificationKind.Story, Guid.NewGuid(), "Storie", "Titel", "Toets", null);
        const string user = "member@example.com";
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.SendTestNotificationAsync(user,
            new(Guid.NewGuid(), notification.Kind, notification.ItemId, notification.ItemTitle, notification.Title, notification.Message)));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.QueueManualNotificationAsync(user, notification));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.GetManualNotificationsAsync(user));
        var edit = new AdminNotificationEdit(notification.RequestId, 1, "Titel", "Toets", DateTimeOffset.UtcNow.AddDays(1));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.EditManualNotificationAsync(user, edit));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.DeleteManualNotificationAsync(user, notification.RequestId, 1));
    }

    [TestMethod]
    public async Task ManualNotifications_TestOnlyUsesTheVerifiedAdminAndNeverRequestsABroadcast()
    {
        const string email = " Admin@Example.com ";
        var test = new AdminNotificationTestRequest(Guid.NewGuid(), AdminNotificationKind.Playlist, Guid.NewGuid(),
            " Reeks ", " Slaaptyd! ", " Luister saam ");
        var attempts = 0;
        var admin = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
            {
                StringAssert.Contains(Uri.UnescapeDataString(request.RequestUri!.Query), "email=eq.admin@example.com");
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            }
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/rest/v1/rpc/send_admin_notification_test", request.RequestUri!.AbsolutePath);
            using var doc = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var args = doc.RootElement;
            Assert.AreEqual(7, args.EnumerateObject().Count());
            Assert.AreEqual("admin@example.com", args.GetProperty("p_admin_email").GetString());
            Assert.AreEqual(test.RequestId, args.GetProperty("p_request_id").GetGuid());
            Assert.AreEqual(test.ItemId, args.GetProperty("p_item_id").GetGuid());
            Assert.AreEqual("playlist", args.GetProperty("p_kind").GetString());
            Assert.AreEqual("Reeks", args.GetProperty("p_item_title").GetString());
            Assert.AreEqual("Slaaptyd!", args.GetProperty("p_title").GetString());
            Assert.AreEqual("Luister saam", args.GetProperty("p_message").GetString());
            return JsonResponse(++attempts switch
            {
                1 => """{"inboxCreated":true,"pushDevices":2}""",
                2 => """{"inboxCreated":true,"pushDevices":0}""",
                _ => """{"inboxCreated":false,"accountUnavailable":true}"""
            });
        }));
        Assert.IsFalse((await admin.SendTestNotificationAsync(email, test with { ItemId = null })).InboxCreated);
        Assert.IsFalse((await admin.SendTestNotificationAsync(email, test with { RequestId = Guid.Empty })).InboxCreated);
        Assert.IsFalse((await admin.SendTestNotificationAsync(email, test with { Title = " " })).InboxCreated);
        Assert.IsFalse((await admin.SendTestNotificationAsync(email, test with { Message = new string('a', 201) })).InboxCreated);
        Assert.AreEqual(0, attempts);
        Assert.AreEqual(new AdminNotificationTestResult(true, 2), await admin.SendTestNotificationAsync(email, test));
        Assert.AreEqual(new AdminNotificationTestResult(true), await admin.SendTestNotificationAsync(email, test));
        Assert.AreEqual(new AdminNotificationTestResult(false, AccountUnavailable: true), await admin.SendTestNotificationAsync(email, test));
        Assert.AreEqual(3, attempts);
    }

    [TestMethod]
    public async Task ManualNotifications_EditAndDeleteUseTheOriginalRequestIdAndExpectedRevision()
    {
        const string email = "admin@example.com";
        var later = new DateTimeOffset(2099, 6, 12, 16, 45, 0, TimeSpan.FromHours(2));
        var notification = new AdminNotificationRequest(Guid.NewGuid(), AdminNotificationKind.Playlist, Guid.NewGuid(), "Reeks", "Slaaptyd!", "Luister", later);
        var sends = 0;
        var edits = 0;
        var deletes = 0;
        var admin = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            if (request.RequestUri!.AbsolutePath == "/rest/v1/rpc/queue_manual_notification")
            {
                sends++;
                using var doc = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var row = doc.RootElement;
                Assert.AreEqual("playlist", row.GetProperty("p_kind").GetString());
                Assert.AreEqual(notification.RequestId, row.GetProperty("p_request_id").GetGuid());
                Assert.AreEqual(notification.ItemId, row.GetProperty("p_item_id").GetGuid());
                Assert.AreEqual("Reeks", row.GetProperty("p_item_title").GetString());
                Assert.AreEqual("Slaaptyd!", row.GetProperty("p_title").GetString());
                Assert.AreEqual("Luister", row.GetProperty("p_message").GetString());
                Assert.AreEqual(later.UtcDateTime, row.GetProperty("p_scheduled_for").GetDateTimeOffset().UtcDateTime);
                return JsonResponse("true");
            }
            if (request.Method == HttpMethod.Get)
            {
                Assert.AreEqual("/rest/v1/admin_manual_notifications", request.RequestUri.AbsolutePath);
                StringAssert.Contains(request.RequestUri.Query, "revision");
                StringAssert.Contains(request.RequestUri.Query, "image_path");
                return JsonResponse(JsonSerializer.Serialize(new[] { new { request_id = notification.RequestId,
                    revision = 3, item_id = notification.ItemId, item_title = "Reeks", image_path = "/reeks.jpg",
                    kind = "playlist", title = "Slaaptyd!", message = "Luister", scheduled_for = later, state = "pending" } }));
            }
            Assert.AreEqual(HttpMethod.Post, request.Method);
            using var mutation = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var args = mutation.RootElement;
            Assert.AreEqual(notification.RequestId, args.GetProperty("p_request_id").GetGuid());
            Assert.AreEqual(3, args.GetProperty("p_revision").GetInt32());
            Assert.IsFalse(args.TryGetProperty("p_item_id", out _));
            if (request.RequestUri.AbsolutePath == "/rest/v1/rpc/edit_manual_notification")
            {
                Assert.AreEqual("Môre", args.GetProperty("p_title").GetString());
                Assert.AreEqual("Luister saam", args.GetProperty("p_message").GetString());
                Assert.AreEqual(later.AddDays(1).UtcDateTime, args.GetProperty("p_scheduled_for").GetDateTimeOffset().UtcDateTime);
                return JsonResponse(++edits == 1 ? "true" : "false");
            }
            Assert.AreEqual("/rest/v1/rpc/delete_manual_notification", request.RequestUri.AbsolutePath);
            return JsonResponse(++deletes == 1 ? "true" : "false");
        }));
        Assert.IsFalse(await admin.QueueManualNotificationAsync(email, notification with { ScheduledFor = DateTimeOffset.UtcNow.AddMinutes(-1) }));
        Assert.IsFalse(await admin.QueueManualNotificationAsync(email, notification with { Message = " " }));
        Assert.IsFalse(await admin.QueueManualNotificationAsync(email, notification with { Title = " " }));
        Assert.IsFalse(await admin.QueueManualNotificationAsync(email, notification with { Title = new string('a', 121) }));
        Assert.IsTrue(await admin.QueueManualNotificationAsync(email, notification));
        Assert.AreEqual(1, sends);
        var entry = (await admin.GetManualNotificationsAsync(email)).Single();
        Assert.AreEqual(notification.RequestId, entry.RequestId);
        Assert.AreEqual(notification.ItemTitle, entry.ItemTitle);
        Assert.AreEqual(notification.Title, entry.Title);
        Assert.AreEqual(later, entry.ScheduledFor);
        Assert.AreEqual(3, entry.Revision);
        Assert.AreEqual(notification.ItemId, entry.ItemId);
        Assert.AreEqual("/reeks.jpg", entry.ImagePath);
        var edit = new AdminNotificationEdit(entry.RequestId, entry.Revision, " Môre ", " Luister saam ", later.AddDays(1));
        Assert.IsFalse(await admin.EditManualNotificationAsync(email, edit with { ScheduledFor = DateTimeOffset.UtcNow.AddMinutes(-1) }));
        Assert.IsFalse(await admin.EditManualNotificationAsync(email, edit with { Title = " " }));
        Assert.IsFalse(await admin.EditManualNotificationAsync(email, edit with { Message = new string('a', 201) }));
        Assert.IsTrue(await admin.EditManualNotificationAsync(email, edit));
        Assert.IsFalse(await admin.EditManualNotificationAsync(email, edit));
        Assert.IsTrue(await admin.DeleteManualNotificationAsync(email, entry.RequestId, entry.Revision));
        Assert.IsFalse(await admin.DeleteManualNotificationAsync(email, entry.RequestId, entry.Revision));
        Assert.AreEqual(1, sends);
        Assert.AreEqual(2, edits);
        Assert.AreEqual(2, deletes);
    }

    [TestMethod]
    public async Task ManualNotifications_ProductsDefaultToSilentAndCanOptInOnCreateOnly()
    {
        const string email = "admin@example.com";
        var later = DateTimeOffset.UtcNow.AddDays(2);
        var writes = 0;
        var admin = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            Assert.AreEqual("/rest/v1/store_products", request.RequestUri!.AbsolutePath);
            using var doc = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var row = doc.RootElement[0];
            if (++writes == 1)
                Assert.IsFalse(row.TryGetProperty("queue_publication_notification", out _));
            else
            {
                Assert.IsTrue(row.GetProperty("queue_publication_notification").GetBoolean());
                Assert.AreEqual("Nuus uit die winkel", row.GetProperty("notification_title").GetString());
                Assert.AreEqual("Ontdek die nuwe boek.", row.GetProperty("notification_message").GetString());
                Assert.AreEqual(later, row.GetProperty("notification_scheduled_for").GetDateTimeOffset());
            }
            return JsonResponse("""[{"store_product_id":"11111111-1111-1111-1111-111111111111"}]""");
        }));
        var product = CollectionRequest(null, "kinderboeke");
        Assert.IsTrue((await admin.SaveStoreProductAsync(email, product)).IsSuccess);
        var optedIn = product with { NotifyOnCreate = true, NotificationScheduledFor = later,
            NotificationTitle = "Nuus uit die winkel", NotificationMessage = "Ontdek die nuwe boek." };
        Assert.IsTrue((await admin.SaveStoreProductAsync(email, optedIn)).IsSuccess);
        Assert.IsFalse((await admin.SaveStoreProductAsync(email, optedIn with { IsEnabled = false })).IsSuccess);
        Assert.IsFalse((await admin.SaveStoreProductAsync(email, optedIn with { NotificationTitle = " " })).IsSuccess);
        Assert.IsFalse((await admin.SaveStoreProductAsync(email, optedIn with { NotificationMessage = " " })).IsSuccess);
        Assert.IsFalse((await admin.SaveStoreProductAsync(email, optedIn with { StoreProductId = Guid.NewGuid() })).IsSuccess);
        Assert.AreEqual(2, writes);
    }
}
