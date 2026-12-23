using System.Text.Json;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    public async Task ManualNotifications_ImmediateSendsQueueWithoutADateAndNeverAppearAsEditableSchedules()
    {
        const string email = "admin@example.com";
        var timing = new AdminNotificationSchedule();
        Assert.IsTrue(timing.TryGetScheduledFor(out var scheduledFor));
        Assert.IsNull(scheduledFor);
        var notification = new AdminNotificationRequest(Guid.NewGuid(), AdminNotificationKind.Story, Guid.NewGuid(),
            "Storie", "Luister saam", "Dis storietyd!", scheduledFor);
        var queuedAt = DateTimeOffset.UtcNow;
        var sends = 0;
        var admin = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            if (IsSupabaseGet(request, "/rest/v1/admin_manual_notifications"))
            {
                StringAssert.Contains(request.RequestUri!.Query, "created_at");
                return JsonResponse(JsonSerializer.Serialize(new[] { new {
                    request_id = notification.RequestId, revision = 1, kind = "story", item_id = notification.ItemId,
                    item_title = notification.ItemTitle, title = notification.Title, message = notification.Message,
                    created_at = queuedAt, scheduled_for = queuedAt, state = "pending" } }));
            }
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/rest/v1/rpc/queue_manual_notification", request.RequestUri!.AbsolutePath);
            using var doc = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("p_scheduled_for").ValueKind);
            Assert.AreEqual(notification.RequestId, doc.RootElement.GetProperty("p_request_id").GetGuid());
            sends++;
            return JsonResponse("true");
        }));

        Assert.IsTrue(await admin.QueueManualNotificationAsync(email, notification));
        var entry = (await admin.GetManualNotificationsAsync(email)).Single();
        Assert.AreEqual(1, sends);
        Assert.IsFalse(entry.IsPendingSchedule);
        var scheduled = entry with { ScheduledFor = queuedAt.AddDays(1) };
        Assert.IsTrue(scheduled.IsPendingSchedule);
        Assert.IsFalse((scheduled with { State = "queued" }).IsPendingSchedule);
        Assert.IsFalse((scheduled with { State = "skipped" }).IsPendingSchedule);
    }

    [TestMethod]
    public async Task ManualNotifications_PickerListsOnlyPlayablePublishedItemsAndEnabledProducts()
    {
        var audio = Guid.NewGuid();
        var video = Guid.NewGuid();
        var future = Guid.NewGuid();
        var playlist = Guid.NewGuid();
        var system = Guid.NewGuid();
        var unavailable = Guid.NewGuid();
        var product = Guid.NewGuid();
        var admin = CreateService(new RecordingHandler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            var query = request.RequestUri!.Query;
            switch (request.RequestUri.AbsolutePath)
            {
                case "/rest/v1/admin_users":
                    return JsonResponse("""[{"email":"admin@example.com"}]""");
                case "/rest/v1/stories":
                    StringAssert.Contains(query, "status=eq.published");
                    return JsonResponse($$"""
                        [
                            {"story_id":"{{audio}}","title":" Storie ","slug":"storie","audio_object_key":"s.mp3","thumbnail_image_path":" ","cover_image_path":"~/cover.jpg"},
                            {"story_id":"{{video}}","title":"Video","slug":"film","story_type":"video","video_object_key":"s.mp4"},
                            {"story_id":"{{future}}","title":"Later","slug":"later","audio_object_key":"new.mp3","published_at":"2099-12-31T10:00:00Z"},
                            {"story_id":"{{Guid.NewGuid()}}","title":"No video","slug":"missing","story_type":"video","audio_object_key":"a.mp3"}
                        ]
                        """);
                case "/rest/v1/story_playlists":
                    StringAssert.Contains(query, "is_enabled=eq.true");
                    return JsonResponse($$"""
                        [
                            {"playlist_id":"{{playlist}}","title":"Speellys","slug":"lys","showcase_image_path":"/show.jpg","logo_image_path":"/logo.jpg"},
                            {"playlist_id":"{{system}}","title":"Persoonlik","slug":"my-stories","system_key":"my-stories"},
                            {"playlist_id":"{{unavailable}}","title":"Later","slug":"later"},
                            {"playlist_id":"{{Guid.NewGuid()}}","title":"Alles","slug":"all-stories"}
                        ]
                        """);
                case "/rest/v1/story_playlist_items":
                    return JsonResponse($$"""
                        [
                            {"playlist_id":"{{playlist}}","story_id":"{{video}}"},
                            {"playlist_id":"{{system}}","story_id":"{{audio}}"},
                            {"playlist_id":"{{unavailable}}","story_id":"{{future}}"}
                        ]
                        """);
                case "/rest/v1/store_products":
                    StringAssert.Contains(query, "is_enabled=eq.true");
                    return JsonResponse($$"""[{"store_product_id":"{{product}}","name":"Boek","slug":"boek","image_path":"/boek.jpg"}]""");
                default:
                    throw new InvalidOperationException("Unexpected request.");
            }
        }));
        var targets = await admin.GetManualNotificationTargetsAsync("admin@example.com");
        CollectionAssert.AreEqual(new[] { "Alles", "Boek", "Speellys", "Storie", "Video" }, targets.Select(t => t.Title).ToArray());
        Assert.AreEqual(new AdminNotificationTarget(AdminNotificationKind.Story, audio, "Storie", "storie", "/cover.jpg"), targets[3]);
        Assert.AreEqual(new AdminNotificationTarget(AdminNotificationKind.Playlist, playlist, "Speellys", "lys", "/show.jpg"), targets[2]);
        Assert.AreEqual(new AdminNotificationTarget(AdminNotificationKind.Product, product, "Boek", "boek", "/boek.jpg"), targets[1]);
    }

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
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => admin.GetManualNotificationTargetsAsync(user));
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
