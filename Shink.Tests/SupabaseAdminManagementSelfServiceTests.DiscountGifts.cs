using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    public async Task DiscountGift_CanCreateChangeAndExplicitlyClearThePdf()
    {
        var catalog = new GiftCatalog();
        var id = Guid.NewGuid();
        var saved = new List<Guid?>();
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            if (request.RequestUri!.AbsolutePath == "/rest/v1/subscription_discount_codes")
            {
                using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var row = request.Method == HttpMethod.Post ? json.RootElement[0] : json.RootElement;
                saved.Add(row.GetProperty("gift_resource_document_id").Deserialize<Guid?>());
                return JsonResponse($$"""[{"discount_code_id":"{{id}}"}]""");
            }
            return JsonResponse("[]");
        }), resourceCatalogService: catalog);

        var first = GiftRequest(catalog.DocumentId, "all_stories_monthly", "all_stories_yearly");
        var created = await service.SaveSubscriptionDiscountCodeAsync("admin@example.com", first);
        Assert.AreEqual(id, created.EntityId);

        catalog.DocumentId = Guid.NewGuid();
        catalog.RequiredTier = null;
        var edit = GiftRequest(catalog.DocumentId, "gratis") with { DiscountCodeId = id };
        Assert.IsTrue((await service.SaveSubscriptionDiscountCodeAsync("admin@example.com", edit)).IsSuccess);
        catalog.FailLoad = true;
        Assert.IsTrue((await service.SaveSubscriptionDiscountCodeAsync("admin@example.com", edit with { GiftResourceDocumentId = null })).IsSuccess);
        CollectionAssert.AreEqual(new Guid?[] { first.GiftResourceDocumentId, edit.GiftResourceDocumentId, null }, saved);
    }

    [TestMethod]
    public async Task DiscountGift_RejectsInaccessibleOrUnavailableDocumentsBeforeAnyWrite()
    {
        var catalog = new GiftCatalog();
        var writes = 0;
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            writes++;
            return JsonResponse("[]");
        }), resourceCatalogService: catalog);

        var mixed = GiftRequest(catalog.DocumentId, "all_stories_monthly", "gratis") with { DiscountCodeId = Guid.NewGuid() };
        var paid = GiftRequest(catalog.DocumentId, "all_stories_monthly");
        async Task Reject(AdminSubscriptionDiscountCodeSaveRequest request, string error)
        {
            var result = await service.SaveSubscriptionDiscountCodeAsync("admin@example.com", request);
            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(error, result.ErrorMessage);
        }

        const string unavailable = AdminSubscriptionDiscountCodeSaveRequest.GiftUnavailable;
        await Reject(mixed, unavailable);
        await Reject(paid with { GiftResourceDocumentId = Guid.NewGuid() }, unavailable);
        catalog.Disabled = true;
        await Reject(paid, unavailable);
        catalog.Disabled = false;
        catalog.ContentType = "text/plain";
        await Reject(paid, unavailable);
        catalog.FailLoad = true;
        await Reject(paid, AdminSubscriptionDiscountCodeSaveRequest.GiftLookupFailed);
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task DiscountGift_LoadsParentAndSubcodeSeparatelyAndPreservesSelectionOnLookupFailure()
    {
        var catalog = new GiftCatalog();
        var parentId = Guid.NewGuid();
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            if (IsSupabaseGet(request, "/rest/v1/subscription_discount_codes"))
            {
                StringAssert.Contains(request.RequestUri!.Query, "gift_resource_document_id");
                return JsonResponse($$"""
                    [
                      {"discount_code_id":"{{parentId}}","code":"PARENT","gift_resource_document_id":"{{catalog.DocumentId}}"},
                      {"discount_code_id":"{{Guid.NewGuid()}}","code":"CHILD","is_group_code":true,"parent_discount_code_id":"{{parentId}}"}
                    ]
                    """);
            }
            return JsonResponse(request.RequestUri!.AbsolutePath.EndsWith("admin_discount_use_counts") ? "{}" : "[]");
        }));

        var codes = (await service.GetSubscriptionSettingsAsync("admin@example.com")).DiscountCodes;
        var parent = codes.Single(code => !code.IsGroupCode);
        var child = codes.Single(code => code.IsGroupCode);
        Assert.AreEqual(catalog.DocumentId, parent.GiftResourceDocumentId);
        Assert.IsNull(child.GiftResourceDocumentId);

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var panel = new AdminSettingsPanel();
        var type = panel.GetType();
        type.GetProperty("ResourceCatalog", flags)!.SetValue(panel, catalog);
        type.GetProperty("Logger", flags)!.SetValue(panel, NullLogger<AdminSettingsPanel>.Instance);
        bool CanSave() => (bool)type.GetProperty("GiftEligible", flags)!.GetValue(panel)!;
        Guid? GiftId()
        {
            var editor = type.GetProperty("DiscountCodeEditor", flags)!.GetValue(panel)!;
            return (Guid?)editor.GetType().GetProperty("GiftResourceDocumentId")!.GetValue(editor);
        }

        catalog.FailLoad = true;
        await (Task)type.GetMethod("OpenCodeDialog", flags)!.Invoke(panel, [parent])!;
        Assert.AreEqual(catalog.DocumentId, GiftId());
        Assert.IsFalse(CanSave());
        catalog.FailLoad = false;
        await (Task)type.GetMethod("LoadGiftsAsync", flags)!.Invoke(panel, null)!;
        type.GetMethod("SelectGift", flags)!.Invoke(panel, [null]);
        Assert.AreEqual(catalog.DocumentId, GiftId());
        Assert.IsTrue(CanSave());
        type.GetMethod("RemoveGift", flags)!.Invoke(panel, null);
        Assert.IsNull(GiftId());
        type.GetMethod("EditSubcode", flags)!.Invoke(panel, [child]);
        Assert.IsNull(GiftId());
    }

    private static AdminSubscriptionDiscountCodeSaveRequest GiftRequest(Guid giftId, params string[] tiers) =>
        new(null, "GIFT", null, null, SubscriptionDiscountKinds.FreeAccess, null, SubscriptionDiscountDurations.Lifetime,
            null, false, null, null, null, 0, true, true, true,
            tiers.Select(tier => new AdminSubscriptionDiscountCodeTierSaveItem(tier, 0, 0, 0, null, null, 0, 0, null, null)).ToArray(),
            giftId);

    private sealed class GiftCatalog : IResourceCatalogService
    {
        public Guid DocumentId { get; set; } = Guid.NewGuid();
        public string? RequiredTier { get; set; } = "all_stories_monthly";
        public string ContentType { get; set; } = "application/pdf";
        public bool Disabled { get; set; }
        public bool FailLoad { get; set; }

        public Task<IReadOnlyList<ResourceTypeCatalog>> GetResourceTypesAsync(CancellationToken cancellationToken = default)
        {
            if (FailLoad) throw new HttpRequestException("Resource lookup failed");
            // This cached listing predates a change to the PDF's access requirement.
            return Task.FromResult<IReadOnlyList<ResourceTypeCatalog>>(
                [new(Guid.NewGuid(), "kleur", "Kleur", null, 0, [new(DocumentId, "inkleur.pdf", "Inkleur", "", null, null, 1024, default)])]);
        }

        public Task<ResourceDocumentDownload?> GetDocumentDownloadAsync(Guid resourceDocumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<ResourceDocumentDownload?>(Disabled || resourceDocumentId != DocumentId ? null :
                new(DocumentId, "inkleur.pdf", ContentType, "bucket", "key", RequiredTier, null));

        public Task<ResourceDocumentPreviewDownload?> GetDocumentPreviewAsync(Guid resourceDocumentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
