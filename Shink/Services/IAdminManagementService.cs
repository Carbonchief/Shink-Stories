using System.Text.Json.Serialization;
using Shink.Components.Content;

namespace Shink.Services;

public enum AdminActivityPanel { All, Awards, Usage, Stories, Resources, Blog }
public enum AdminReportPanel { All, Membership, Cancellations, Revenue, Recoveries, Engagement }

public sealed record AdminFinancialOverview(int FreeMembers, int PaidMembers, decimal MonthlyRecurringRevenueZar);

public interface IAdminManagementService
{
    Task<PromotionSettings> GetPromotionSettingsAsync(string? adminEmail, CancellationToken cancellationToken = default);
    Task<PromotionSettings?> SavePromotionAsync(string? adminEmail, WebsitePromotion promotion,
        DateTimeOffset? expectedUpdate, CancellationToken cancellationToken = default);
    Task<WebsitePromotion?> GetActivePromotionAsync(string page, CancellationToken cancellationToken = default);

    Task<bool> IsAdminAsync(string? email, CancellationToken cancellationToken = default);
    Task<bool> ChangeAdminEmailAsync(
        string? currentEmail,
        string? newEmail,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminSubscriberRecord>> GetSubscribersAsync(
        string? adminEmail,
        string? search = null,
        CancellationToken cancellationToken = default);

    Task<AdminSubscriberPageResult> GetSubscribersPageAsync(
        string? adminEmail,
        AdminSubscriberPageRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> UpdateSubscriberAsync(
        string? adminEmail,
        AdminSubscriberUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> CreateSubscriberAsync(
        string? adminEmail,
        AdminSubscriberCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminSubscriberDetailSnapshot?> GetSubscriberDetailAsync(
        string? adminEmail,
        Guid subscriberId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminSubscriptionTierOption>> GetSubscriberAccessTierOptionsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SetSubscriberDisabledAsync(
        string? adminEmail,
        AdminSubscriberDisabledUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> GrantSubscriberAccessAsync(
        string? adminEmail,
        AdminSubscriberAccessGrantRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> CancelSubscriberAccessAsync(
        string? adminEmail,
        AdminSubscriberAccessCancelRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> CancelSubscriberPaidSubscriptionAsync(
        string? adminEmail,
        AdminSubscriberPaidSubscriptionCancelRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SendSubscriberPasswordResetAsync(
        string? adminEmail,
        Guid subscriberId,
        string resetUrl,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> ForceChangeSubscriberPasswordAsync(
        string? adminEmail,
        AdminSubscriberPasswordChangeRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> ResendSubscriberRecoveryEmailAsync(
        string? adminEmail,
        Guid subscriberId,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SendSubscriberSubscriptionRecoveryEmailAsync(
        string? adminEmail,
        Guid subscriberId,
        CancellationToken cancellationToken = default);

    Task<string> ExportSubscribersCsvAsync(
        string? adminEmail,
        AdminSubscriberExportRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminBulkOperationResult> RunSubscriberBulkActionAsync(
        string? adminEmail,
        AdminSubscriberBulkActionRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminStoryRecord>> GetStoriesAsync(
        string? adminEmail,
        string? search = null,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> UpdateStoryAsync(
        string? adminEmail,
        AdminStoryUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SoftDeleteStoryAsync(
        string? adminEmail,
        Guid storyId,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> CreateStoryAsync(
        string? adminEmail,
        AdminStoryCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminPlaylistRecord>> GetPlaylistsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SavePlaylistAsync(
        string? adminEmail,
        AdminPlaylistUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SavePlaylistOrderAsync(
        string? adminEmail,
        IReadOnlyList<Guid> orderedPlaylistIds,
        CancellationToken cancellationToken = default);

    Task<AdminLuisterFeaturedImages?> GetLuisterFeaturedImagesAsync(string? adminEmail, CancellationToken cancellationToken = default);
    Task<bool> SaveLuisterFeaturedImagesAsync(string? adminEmail, DateTimeOffset expectedUpdate,
        IReadOnlyList<LuisterFeaturedImage> images, CancellationToken cancellationToken = default);

    Task<AdminSpeellysteCarouselSettings?> GetSpeellysteCarouselSettingsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminSpeellysteSettingsSaveResult> SaveSpeellysteCarouselSettingsAsync(
        string? adminEmail,
        AdminSpeellysteCarouselSettings expected,
        AdminSpeellysteCarouselSettings settings,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SavePlaylistStoriesAsync(
        string? adminEmail,
        Guid playlistId,
        IReadOnlyList<AdminPlaylistStorySaveItem> orderedStories,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminNotificationTarget>> GetManualNotificationTargetsAsync(string? adminEmail, CancellationToken cancellationToken = default);
    Task<AdminNotificationTestResult> SendTestNotificationAsync(string? adminEmail, AdminNotificationTestRequest request, CancellationToken cancellationToken = default);
    Task<bool> QueueManualNotificationAsync(string? adminEmail, AdminNotificationRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdminNotificationEntry>> GetManualNotificationsAsync(string? adminEmail, CancellationToken cancellationToken = default);
    Task<bool> EditManualNotificationAsync(string? adminEmail, AdminNotificationEdit edit, CancellationToken cancellationToken = default);
    Task<bool> DeleteManualNotificationAsync(string? adminEmail, Guid requestId, int revision, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminStoreProductRecord>> GetStoreProductsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoreProductCollection>> GetStoreCollectionsAsync(string? adminEmail, CancellationToken cancellationToken = default);
    Task<StoreProductCollection?> CreateStoreCollectionAsync(string? adminEmail, string name, CancellationToken cancellationToken = default);
    Task<bool> ReorderStoreProductsAsync(string? adminEmail, IReadOnlyList<AdminStoreProductRecord> products, CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SaveStoreProductAsync(
        string? adminEmail,
        AdminStoreProductSaveRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> DeleteStoreProductAsync(
        string? adminEmail,
        Guid storeProductId,
        CancellationToken cancellationToken = default);

    Task<AdminStoreOrderPage> GetStoreOrdersPageAsync(
        string? adminEmail, int pageIndex, int pageSize, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminNewSubscriber>> GetNewSubscribersAsync(
        string? adminEmail, DateOnly from, DateOnly through, CancellationToken cancellationToken = default);

    Task<AdminSiteVisitorsReport?> GetSiteVisitorsAsync(string? adminEmail, DateOnly from, DateOnly through,
        bool forceRefresh = false, CancellationToken cancellationToken = default);

    Task<AdminStoreAnalyticsSnapshot> GetStoreAnalyticsAsync(
        string? adminEmail, int days, bool forceRefresh = false, CancellationToken cancellationToken = default,
        Func<AdminStoreAnalyticsSnapshot, Task>? onSalesLoaded = null);

    Task<StoreOrderRecord?> GetStoreOrderAsync(
        string? adminEmail, Guid orderId, CancellationToken cancellationToken = default);

    Task<DateTimeOffset?> MarkStoreOrderShippedAsync(
        string? adminEmail, Guid orderId, CancellationToken cancellationToken = default);

    Task<AdminSchoolSetupSnapshot> GetSchoolSetupsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SaveSchoolSetupAsync(
        string? adminEmail,
        AdminSchoolSetupSaveRequest request,
        CancellationToken cancellationToken = default);

    Task<SchoolDashboardSnapshot> GetAdminSchoolDashboardAsync(
        string? adminEmail,
        Guid schoolAccountId,
        CancellationToken cancellationToken = default);

    Task<SchoolOperationResult> InviteAdminSchoolSeatAsync(
        string? adminEmail,
        Guid schoolAccountId,
        SchoolInviteTeacherRequest request,
        CancellationToken cancellationToken = default);

    Task<SchoolOperationResult> RemoveAdminSchoolSeatAsync(
        string? adminEmail,
        Guid schoolAccountId,
        Guid seatId,
        CancellationToken cancellationToken = default);

    Task<SchoolSeatStatsSnapshot?> GetAdminSchoolSeatStatsAsync(
        string? adminEmail,
        Guid schoolAccountId,
        Guid seatId,
        CancellationToken cancellationToken = default);

    Task<AdminAnalyticsSnapshot> GetAnalyticsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false,
        AdminActivityPanel panel = AdminActivityPanel.All);

    Task<AdminSubscriptionSettingsSnapshot> GetSubscriptionSettingsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<Guid>> FindDiscountCodesByEmailAsync(string? adminEmail, string search, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, string>> GetSubcodeUsersAsync(string? adminEmail, Guid parentId, CancellationToken cancellationToken = default);
    Task<AdminDiscountUsePage> GetDiscountUsePageAsync(string? adminEmail, Guid codeId, int page, int size, string? sort, bool descending, CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SaveSubscriptionSettingsAsync(
        string? adminEmail,
        AdminSubscriptionSettingsUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminSubscriptionTypeSaveResult> SaveSubscriptionTypeAsync(
        string? adminEmail,
        AdminSubscriptionTypeSaveRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SaveSubscriptionDiscountCodeAsync(
        string? adminEmail,
        AdminSubscriptionDiscountCodeSaveRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> ImportWordPressSubscriptionDiscountCodesAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminSubscriberReportsSnapshot> GetSubscriberReportsAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default,
        bool includeEngagement = true,
        bool forceRefresh = false,
        AdminReportPanel panel = AdminReportPanel.All,
        Func<AdminFinancialOverview, Task>? onOverviewLoaded = null);

    Task<IReadOnlyList<AdminResourceTypeRecord>> GetResourceTypesAsync(
        string? adminEmail,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> SaveResourceTypeAsync(
        string? adminEmail,
        AdminResourceTypeUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> DeleteResourceTypeAsync(
        string? adminEmail,
        Guid resourceTypeId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminResourceDocumentRecord>> GetResourceDocumentsAsync(
        string? adminEmail,
        Guid resourceTypeId,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> CreateResourceDocumentAsync(
        string? adminEmail,
        AdminResourceDocumentCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> UpdateResourceDocumentAsync(
        string? adminEmail,
        AdminResourceDocumentUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> UpdateResourceDocumentAccessTierAsync(
        string? adminEmail,
        AdminResourceDocumentAccessTierUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<AdminOperationResult> DeleteResourceDocumentAsync(
        string? adminEmail,
        Guid resourceDocumentId,
        CancellationToken cancellationToken = default);
}

public sealed record AdminOperationResult(bool IsSuccess, string? ErrorMessage = null, Guid? EntityId = null);

public sealed record AdminSchoolSetupSnapshot(
    IReadOnlyList<AdminSchoolAccountRecord> Schools,
    IReadOnlyList<AdminSchoolPlanOption> Plans);

public sealed record AdminSchoolAccountRecord(
    Guid SchoolAccountId,
    string SchoolName,
    string AdminEmail,
    string PlanTierCode,
    string PlanName,
    int SlotLimit,
    bool AdminUsesSlot,
    string Status,
    int ActiveSeatCount,
    int InvitedSeatCount,
    int AcceptedSeatCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? AccessExpiresAt);

public sealed record AdminSchoolPlanOption(
    string TierCode,
    string Name,
    decimal Amount,
    int SlotLimit);

public sealed record AdminSchoolSetupSaveRequest(
    Guid? SchoolAccountId,
    string? SchoolName,
    string? AdminEmail,
    string? PlanTierCode,
    bool AdminUsesSlot,
    string? Status,
    DateTimeOffset? AccessExpiresAt);

public sealed record AdminSubscriberPageRequest(
    int PageIndex,
    int PageSize,
    string? Search = null,
    string? SortLabel = null,
    bool SortDescending = false,
    string? SubscriberText = null,
    string? MobileText = null,
    string? TierText = null,
    string? SourceSystem = null,
    string? PaymentProvider = null,
    string? SubscriptionStatus = null,
    string? AccessFilter = null,
    DateOnly? SubscribedFrom = null,
    DateOnly? SubscribedTo = null,
    DateOnly? NextPaymentFrom = null,
    DateOnly? NextPaymentTo = null);

public sealed record AdminSubscriberPageResult(
    IReadOnlyList<AdminSubscriberRecord> Items,
    int TotalCount);

public sealed record AdminSubscriberRecord(
    Guid SubscriberId,
    string Email,
    string? FirstName,
    string? LastName,
    string? DisplayName,
    string? MobileNumber,
    string? ProfileImageUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> ActiveTierCodes,
    IReadOnlyList<AdminSubscriberTierSummary> ActiveTierSummaries,
    string? PaymentProvider,
    string? SubscriptionSourceSystem,
    string? SubscriptionStatus,
    DateTimeOffset? SubscribedAt,
    DateTimeOffset? NextPaymentDueAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? DisabledAt = null,
    string? DisabledByAdminEmail = null,
    string? DisabledReason = null);

public sealed record AdminSubscriberTierSummary(
    string TierCode,
    decimal? BillingAmountZar);

public sealed record AdminSubscriberUpdateRequest(
    Guid SubscriberId,
    string? FirstName,
    string? LastName,
    string? DisplayName,
    string? MobileNumber,
    string? Email = null);

public sealed record AdminSubscriberCreateRequest(
    string? Email,
    string? FirstName,
    string? LastName,
    string? DisplayName,
    string? MobileNumber,
    string? Password);

public sealed record AdminSubscriberPasswordChangeRequest(
    Guid SubscriberId,
    string? NewPassword);

public sealed record AdminSubscriberDisabledUpdateRequest(
    Guid SubscriberId,
    bool IsDisabled,
    string? Reason);

public sealed record AdminSubscriberAccessGrantRequest(
    Guid SubscriberId,
    string? TierCode,
    DateTimeOffset? ExpiresAt,
    string? Reason);

public sealed record AdminSubscriberAccessCancelRequest(
    Guid SubscriberId,
    Guid SubscriptionId,
    string? Reason);

public sealed record AdminSubscriberPaidSubscriptionCancelRequest(
    Guid SubscriberId,
    Guid SubscriptionId,
    string? Reason);

public sealed record AdminSubscriberExportRequest(
    AdminSubscriberPageRequest PageRequest,
    IReadOnlyList<Guid>? SelectedSubscriberIds = null);

public sealed record AdminSubscriberBulkActionRequest(
    AdminSubscriberBulkAction Action,
    IReadOnlyList<Guid> SubscriberIds,
    string? Reason,
    string? ResetUrl = null);

public sealed record AdminBulkOperationResult(
    bool IsSuccess,
    int RequestedCount,
    int SucceededCount,
    IReadOnlyList<string> ErrorMessages);

public enum AdminSubscriberBulkAction
{
    Disable = 0,
    Enable = 1,
    SendPasswordReset = 2
}

public sealed record AdminSubscriberDetailSnapshot(
    AdminSubscriberRecord Subscriber,
    IReadOnlyList<AdminSubscriberSubscriptionRecord> Subscriptions,
    IReadOnlyList<AdminSubscriberBillingEventRecord> BillingEvents,
    IReadOnlyList<AdminSubscriberStoreOrderRecord> StoreOrders,
    IReadOnlyList<AdminSubscriberActivityRecord> Activity,
    IReadOnlyList<AdminSubscriberRecoveryRecord> Recoveries,
    IReadOnlyList<AdminSubscriberNotificationRecord> Notifications,
    IReadOnlyList<AdminSubscriptionTierOption> TierOptions,
    IReadOnlyList<AdminSubscriberAuditRecord> AuditTrail)
{
    public static AdminSubscriberDetailSnapshot Empty(AdminSubscriberRecord subscriber) => new(
        subscriber,
        Array.Empty<AdminSubscriberSubscriptionRecord>(),
        Array.Empty<AdminSubscriberBillingEventRecord>(),
        Array.Empty<AdminSubscriberStoreOrderRecord>(),
        Array.Empty<AdminSubscriberActivityRecord>(),
        Array.Empty<AdminSubscriberRecoveryRecord>(),
        Array.Empty<AdminSubscriberNotificationRecord>(),
        Array.Empty<AdminSubscriptionTierOption>(),
        Array.Empty<AdminSubscriberAuditRecord>());
}

public sealed record AdminSubscriberSubscriptionRecord(
    Guid SubscriptionId,
    string TierCode,
    string TierName,
    string Provider,
    string SourceSystem,
    string Status,
    DateTimeOffset? SubscribedAt,
    DateTimeOffset? NextRenewalAt,
    DateTimeOffset? CancelledAt,
    string? ProviderPaymentId,
    string? ProviderTransactionId,
    bool HasProviderToken,
    bool IsAdminOverride,
    bool IsReadOnly,
    decimal? BillingAmountZar = null);

public sealed record AdminSubscriberBillingEventRecord(
    DateTimeOffset ReceivedAt,
    string Provider,
    string? EventType,
    string? EventStatus,
    string? ProviderPaymentId,
    string? ProviderTransactionId);

public sealed record AdminSubscriberStoreOrderRecord(
    Guid OrderId,
    string OrderReference,
    string ProductName,
    decimal TotalPriceZar,
    string PaymentStatus,
    string Provider,
    string? ProviderTransactionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt);

public sealed record AdminSubscriberActivityRecord(
    DateTimeOffset OccurredAt,
    string ActivityType,
    string Summary,
    string? Details);

public sealed record AdminSubscriberRecoveryRecord(
    string RecoveryId,
    string RecoveryType,
    string Status,
    string? SourceKey,
    string? Provider,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    string? Resolution);

public sealed record AdminSubscriberNotificationRecord(
    Guid NotificationId,
    string NotificationType,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    DateTimeOffset? ClearedAt);

public sealed record AdminSubscriptionTierOption(
    string TierCode,
    string DisplayName,
    decimal PriceZar,
    bool IsActive);

public sealed record AdminSubscriberAuditRecord(
    DateTimeOffset CreatedAt,
    string AdminEmail,
    string ActionKey,
    string? Notes);

public sealed record AdminStoryRecord(
    Guid StoryId,
    string Slug,
    string Title,
    string? Summary,
    string? Description,
    string? YouTubeUrl,
    IReadOnlyList<AdminStoryTestQuestion> TestQuestions,
    string? CoverImagePath,
    string? ThumbnailImagePath,
    string AudioProvider,
    string? AudioBucket,
    string? AudioObjectKey,
    string? AudioContentType,
    string StoryType,
    string AccessLevel,
    string Status,
    int SortOrder,
    DateTimeOffset? PublishedAt,
    int? DurationSeconds,
    DateTimeOffset? UpdatedAt,
    AdminStorySummaryDetails? SummaryDetails = null,
    string? VideoBucket = null,
    string? VideoObjectKey = null,
    string? VideoContentType = null);

public sealed record AdminStoryUpdateRequest(
    Guid StoryId,
    string Slug,
    string Title,
    string? Summary,
    string? Description,
    string? YouTubeUrl,
    IReadOnlyList<AdminStoryTestQuestion> TestQuestions,
    string? CoverImagePath,
    string? ThumbnailImagePath,
    string AudioProvider,
    string? AudioBucket,
    string? AudioObjectKey,
    string? AudioContentType,
    string StoryType,
    string AccessLevel,
    string Status,
    int SortOrder,
    DateTimeOffset? PublishedAt,
    int? DurationSeconds,
    AdminStorySummaryDetails? SummaryDetails = null,
    string? VideoBucket = null,
    string? VideoObjectKey = null,
    string? VideoContentType = null);

public sealed record AdminStoryCreateRequest(
    string Slug,
    string Title,
    string? Summary,
    string? Description,
    string? YouTubeUrl,
    IReadOnlyList<AdminStoryTestQuestion> TestQuestions,
    string? CoverImagePath,
    string? ThumbnailImagePath,
    string? AudioBucket,
    string? AudioObjectKey,
    string? AudioContentType,
    string StoryType,
    string AccessLevel,
    string Status,
    int SortOrder,
    DateTimeOffset? PublishedAt,
    int? DurationSeconds,
    AdminStorySummaryDetails? SummaryDetails = null,
    bool SendPublishedNotification = true,
    string? VideoBucket = null,
    string? VideoObjectKey = null,
    string? VideoContentType = null);

public sealed record AdminStorySummaryDetails(
    string? Synopsis,
    IReadOnlyList<string> Lessons,
    IReadOnlyList<string> Values,
    IReadOnlyList<string> ConversationQuestions,
    IReadOnlyList<string> Characters,
    StoryExtraLinks? Extras = null)
{
    public static AdminStorySummaryDetails Empty { get; } = new(
        Synopsis: null,
        Lessons: Array.Empty<string>(),
        Values: Array.Empty<string>(),
        ConversationQuestions: Array.Empty<string>(),
        Characters: Array.Empty<string>());
}

public sealed record AdminStoryTestQuestion(
    [property: JsonPropertyName("question")] string Question,
    [property: JsonPropertyName("option_a")] string OptionA,
    [property: JsonPropertyName("option_b")] string OptionB,
    [property: JsonPropertyName("correct_option")] string CorrectOption,
    [property: JsonPropertyName("option_c")] string? OptionC = null);

public sealed record AdminPlaylistRecord(
    Guid PlaylistId,
    string Slug,
    string Title,
    bool IsSystemPlaylist,
    string? SystemKey,
    string? Description,
    string? LogoImagePath,
    string? BackdropImagePath,
    string? ShowcaseImagePath,
    string? AccentColorHex,
    string? AccentColorEndHex,
    string? FontColorHex,
    int SortOrder,
    int? MaxItems,
    bool IsEnabled,
    bool ShowOnHome,
    bool IncludeInSpeellysteCarousel,
    bool ShowShowcaseImageOnLuisterPage,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<AdminPlaylistStoryItem> Stories);

public sealed record AdminPlaylistStoryItem(
    Guid StoryId,
    string StorySlug,
    string StoryTitle,
    int SortOrder,
    bool IsShowcase);

public sealed record AdminPlaylistStorySaveItem(
    Guid StoryId,
    bool IsShowcase);

public sealed record AdminLuisterFeaturedImages(
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("luister_featured_images")] IReadOnlyList<LuisterFeaturedImage> Images);

public sealed record AdminSpeellysteCarouselSettings(
    IReadOnlyList<Guid> PlaylistOrder,
    IReadOnlyList<Guid> SquarePlaylistIds,
    Guid? FeaturedPlaylistId);

public enum AdminSpeellysteSettingsSaveResult
{
    Failed,
    Saved,
    Conflict
}

public sealed record AdminPlaylistUpdateRequest(
    Guid? PlaylistId,
    string Slug,
    string Title,
    string? Description,
    string? LogoImagePath,
    string? BackdropImagePath,
    string? ShowcaseImagePath,
    string? AccentColorHex,
    string? AccentColorEndHex,
    string? FontColorHex,
    int SortOrder,
    int? MaxItems,
    bool IsEnabled,
    bool ShowOnHome,
    bool IncludeInSpeellysteCarousel,
    bool ShowShowcaseImageOnLuisterPage);

public sealed record AdminStoreProductRecord(
    Guid StoreProductId,
    string Slug,
    string Name,
    string? Description,
    string ImagePath,
    string AltText,
    string? ThemeClass,
    decimal UnitPriceZar,
    int SortOrder,
    bool IsEnabled,
    bool WaivesDeliveryFee,
    DateTimeOffset? UpdatedAt,
    string CollectionSlug = StoreProductCollections.StoryBuddies);

public enum AdminNotificationKind { Story, Playlist, Product }

public sealed record AdminNotificationTarget(AdminNotificationKind Kind, Guid ItemId, string Title, string Slug, string? ImagePath);

public sealed record AdminNotificationTestRequest(Guid RequestId, AdminNotificationKind Kind, Guid? ItemId,
    string ItemTitle, string Title, string Message);

public sealed record AdminNotificationTestResult(bool InboxCreated, int PushDevices = 0, bool AccountUnavailable = false);

public sealed record AdminNotificationRequest(Guid RequestId, AdminNotificationKind Kind, Guid ItemId,
    string ItemTitle, string Title, string Message, DateTimeOffset? ScheduledFor)
{
    public const int TitleLimit = 120;
    public const int MessageLimit = 200;
    public const string NewProductMessage = "Nou beskikbaar in die Schink-winkel.";

    public static bool IsValidText(string? title, string? message) =>
        !string.IsNullOrWhiteSpace(title) && title.Length <= TitleLimit &&
        !string.IsNullOrWhiteSpace(message) && message.Length <= MessageLimit;
}

public sealed record AdminNotificationEdit(Guid RequestId, int Revision, string Title, string Message, DateTimeOffset ScheduledFor);

public sealed record AdminNotificationEntry(
    [property: JsonPropertyName("request_id")] Guid RequestId,
    int Revision,
    string Kind,
    [property: JsonPropertyName("item_id")] Guid ItemId,
    [property: JsonPropertyName("item_title")] string ItemTitle,
    string Title,
    string Message,
    [property: JsonPropertyName("scheduled_for")] DateTimeOffset ScheduledFor,
    string State,
    [property: JsonPropertyName("image_path")] string? ImagePath)
{
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; init; }

    // For immediate sends the queue sets both timestamps to the same transaction time.
    public bool IsPendingSchedule => State == "pending" && ScheduledFor > CreatedAt;
}

public sealed record AdminStoreProductSaveRequest(
    Guid? StoreProductId,
    string Slug,
    string Name,
    string? Description,
    string ImagePath,
    string? AltText,
    string? ThemeClass,
    decimal UnitPriceZar,
    int SortOrder,
    bool IsEnabled,
    bool WaivesDeliveryFee,
    string CollectionSlug = StoreProductCollections.StoryBuddies,
    bool NotifyOnCreate = false,
    DateTimeOffset? NotificationScheduledFor = null,
    string? NotificationTitle = null,
    string? NotificationMessage = null);

public sealed record AdminSubscriptionSettingsSnapshot(
    bool SignupCodeBypassEnabled,
    IReadOnlyList<AdminSubscriptionTypeRecord> SubscriptionTypes,
    IReadOnlyList<AdminSubscriptionDiscountCodeRecord> DiscountCodes);

public sealed record AdminSubscriptionSettingsUpdateRequest(
    bool SignupCodeBypassEnabled);

public sealed record AdminSubscriptionTypeRecord(
    string TierCode,
    string DisplayName,
    string? Description,
    int BillingPeriodMonths,
    decimal PriceZar,
    string PayFastPlanSlug,
    string? PaystackPlanCode,
    bool IsActive);

public sealed record AdminSubscriptionTypeSaveResult(bool IsSuccess, string? ErrorMessage = null, AdminSubscriptionTypeRecord? SavedTier = null);

public sealed record AdminSubscriptionTypeSaveRequest(
    string TierCode,
    string DisplayName,
    string? Description,
    int BillingPeriodMonths,
    decimal PriceZar,
    string PayFastPlanSlug,
    string? PaystackPlanCode,
    bool IsActive);

public sealed record AdminSubscriptionDiscountCodeRecord(
    Guid DiscountCodeId,
    string Code,
    string? DisplayName,
    string? Description,
    string DiscountKind,
    decimal? DiscountPercent,
    string DiscountDuration,
    int? DiscountPaymentCount,
    bool IsGroupCode,
    Guid? ParentDiscountCodeId,
    string? ParentCode,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpiresAt,
    int MaxUses,
    bool OneUsePerUser,
    bool BypassPayment,
    bool IsActive,
    string SourceSystem,
    int UsedCount,
    int GroupCodeCount,
    IReadOnlyList<AdminSubscriptionDiscountCodeTierRecord> TierMappings,
    Guid? GiftResourceDocumentId = null);

public sealed record AdminDiscountUsePage(IReadOnlyList<AdminSubscriptionDiscountCodeUseRecord> Items, int Total);

public sealed record AdminSubscriptionDiscountCodeTierRecord(
    string TierCode,
    string TierName,
    decimal InitialPaymentZar,
    decimal BillingAmountZar,
    int CycleNumber,
    string? CyclePeriod,
    int? BillingLimit,
    decimal TrialAmountZar,
    int TrialLimit,
    int? ExpirationNumber,
    string? ExpirationPeriod);

public sealed record AdminSubscriptionDiscountCodeUseRecord(
    Guid? RedemptionId,
    string Email,
    string? TierCode,
    DateTimeOffset RedeemedAt,
    DateTimeOffset? AccessEndsAt,
    string SourceSystem);

public sealed record AdminSubscriptionDiscountCodeSaveRequest(
    Guid? DiscountCodeId,
    string Code,
    string? DisplayName,
    string? Description,
    string DiscountKind,
    decimal? DiscountPercent,
    string DiscountDuration,
    int? DiscountPaymentCount,
    bool IsGroupCode,
    Guid? ParentDiscountCodeId,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpiresAt,
    int MaxUses,
    bool OneUsePerUser,
    bool BypassPayment,
    bool IsActive,
    IReadOnlyList<AdminSubscriptionDiscountCodeTierSaveItem> TierMappings,
    Guid? GiftResourceDocumentId = null)
{
    internal const string GiftUnavailable = "Die gekose PDF is nie vir al die gekoppelde planne beskikbaar nie. Kies 'n ander PDF of verwyder die geskenk.";
    internal const string GiftLookupFailed = "Kon nie die PDF nagaan nie. Probeer weer.";

    // Each redemption grants one of the mapped plans, never their combined access.
    internal static bool CanOpenGift(ResourceDocumentItem document, IEnumerable<string> tierCodes) =>
        tierCodes.All(tier => document.IsAvailableFor([tier.Trim()]));
}

public sealed record AdminSubscriptionDiscountCodeTierSaveItem(
    string TierCode,
    decimal InitialPaymentZar,
    decimal BillingAmountZar,
    int CycleNumber,
    string? CyclePeriod,
    int? BillingLimit,
    decimal TrialAmountZar,
    int TrialLimit,
    int? ExpirationNumber,
    string? ExpirationPeriod);

public sealed record AdminStoryAnalyticsSummary(
    [property: JsonPropertyName("total_views")] int TotalViews,
    [property: JsonPropertyName("unique_viewers")] int UniqueViewers,
    [property: JsonPropertyName("unique_viewed_stories")] int UniqueViewedStories,
    [property: JsonPropertyName("last_view_at")] DateTimeOffset? LastViewAt,
    [property: JsonPropertyName("total_listen_events")] int TotalListenEvents,
    [property: JsonPropertyName("unique_listeners")] int UniqueListeners,
    [property: JsonPropertyName("unique_listened_stories")] int UniqueListenedStories,
    [property: JsonPropertyName("total_listen_sessions")] int TotalListenSessions,
    [property: JsonPropertyName("total_listened_seconds")] decimal TotalListenedSeconds,
    [property: JsonPropertyName("average_listened_seconds_per_session")] decimal AverageListenedSecondsPerSession,
    [property: JsonPropertyName("last_listen_at")] DateTimeOffset? LastListenAt,
    [property: JsonPropertyName("total_favorites")] int TotalFavorites,
    [property: JsonPropertyName("unique_favoriters")] int UniqueFavoriters,
    [property: JsonPropertyName("last_favorite_at")] DateTimeOffset? LastFavoriteAt);

public sealed record AdminAnalyticsDailyActivityPoint(
    [property: JsonPropertyName("activity_date")] DateOnly ActivityDate,
    [property: JsonPropertyName("total_views")] int TotalViews,
    [property: JsonPropertyName("total_listen_sessions")] int TotalListenSessions,
    [property: JsonPropertyName("total_listened_seconds")] decimal TotalListenedSeconds,
    [property: JsonPropertyName("total_favorites")] int TotalFavorites);

public sealed record AdminAnalyticsTopStoryRecord(
    [property: JsonPropertyName("story_slug")] string StorySlug,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("total_views")] int TotalViews,
    [property: JsonPropertyName("unique_viewers")] int UniqueViewers,
    [property: JsonPropertyName("total_listen_sessions")] int TotalListenSessions,
    [property: JsonPropertyName("total_listened_seconds")] decimal TotalListenedSeconds,
    [property: JsonPropertyName("total_favorites")] int TotalFavorites,
    [property: JsonPropertyName("last_activity_at")] DateTimeOffset? LastActivityAt);

public sealed record AdminAnalyticsTopCompletionStoryRecord(
    [property: JsonPropertyName("story_slug")] string StorySlug,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("total_listen_sessions")] int TotalListenSessions,
    [property: JsonPropertyName("completed_listen_sessions")] int CompletedListenSessions,
    [property: JsonPropertyName("completion_rate_percent")] decimal CompletionRatePercent,
    [property: JsonPropertyName("total_listened_seconds")] decimal TotalListenedSeconds,
    [property: JsonPropertyName("last_activity_at")] DateTimeOffset? LastActivityAt);

public sealed record AdminAnalyticsStoryDetailRecord(
    [property: JsonPropertyName("story_slug")] string StorySlug,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("total_views")] int TotalViews,
    [property: JsonPropertyName("unique_viewers")] int UniqueViewers,
    [property: JsonPropertyName("last_view_at")] DateTimeOffset? LastViewAt,
    [property: JsonPropertyName("total_listen_events")] int TotalListenEvents,
    [property: JsonPropertyName("unique_listeners")] int UniqueListeners,
    [property: JsonPropertyName("total_listen_sessions")] int TotalListenSessions,
    [property: JsonPropertyName("total_listened_seconds")] decimal TotalListenedSeconds,
    [property: JsonPropertyName("average_listened_seconds_per_session")] decimal AverageListenedSecondsPerSession,
    [property: JsonPropertyName("last_listen_at")] DateTimeOffset? LastListenAt,
    [property: JsonPropertyName("total_favorites")] int TotalFavorites,
    [property: JsonPropertyName("unique_favoriters")] int UniqueFavoriters,
    [property: JsonPropertyName("last_favorite_at")] DateTimeOffset? LastFavoriteAt,
    [property: JsonPropertyName("last_activity_at")] DateTimeOffset? LastActivityAt);

public sealed record AdminCharacterAnalyticsSummary(
    [property: JsonPropertyName("total_audio_plays")] int TotalAudioPlays,
    [property: JsonPropertyName("unique_subscribers")] int UniqueSubscribers,
    [property: JsonPropertyName("unique_characters")] int UniqueCharacters,
    [property: JsonPropertyName("last_audio_play_at")] DateTimeOffset? LastAudioPlayAt);

public sealed record AdminAnalyticsTopCharacterRecord(
    [property: JsonPropertyName("character_slug")] string CharacterSlug,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("total_audio_plays")] int TotalAudioPlays,
    [property: JsonPropertyName("unique_subscribers")] int UniqueSubscribers,
    [property: JsonPropertyName("last_activity_at")] DateTimeOffset? LastActivityAt);

public sealed record AdminAnalyticsResourceDownloadSummary(
    [property: JsonPropertyName("total_downloads")] int TotalDownloads,
    [property: JsonPropertyName("downloads_last_30_days")] int DownloadsLast30Days,
    [property: JsonPropertyName("last_download_at")] DateTimeOffset? LastDownloadAt,
    [property: JsonPropertyName("items")] IReadOnlyList<AdminAnalyticsResourceDownloadItemRecord> Items);

public sealed record AdminAnalyticsResourceDownloadItemRecord(
    [property: JsonPropertyName("resource_document_id")] Guid ResourceDocumentId,
    [property: JsonPropertyName("resource_slug")] string ResourceSlug,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("total_downloads")] int TotalDownloads,
    [property: JsonPropertyName("downloads_last_30_days")] int DownloadsLast30Days,
    [property: JsonPropertyName("last_download_at")] DateTimeOffset? LastDownloadAt);

public sealed record AdminAnalyticsBlogVisitSummary(
    [property: JsonPropertyName("total_visits")] int TotalVisits,
    [property: JsonPropertyName("visits_last_30_days")] int VisitsLast30Days,
    [property: JsonPropertyName("post_visits")] int PostVisits,
    [property: JsonPropertyName("last_visit_at")] DateTimeOffset? LastVisitAt,
    [property: JsonPropertyName("pages")] IReadOnlyList<AdminAnalyticsBlogVisitPageRecord> Pages);

public sealed record AdminAnalyticsBlogVisitPageRecord(
    [property: JsonPropertyName("page_path")] string PagePath,
    [property: JsonPropertyName("page_title")] string PageTitle,
    [property: JsonPropertyName("total_visits")] int TotalVisits,
    [property: JsonPropertyName("visits_last_30_days")] int VisitsLast30Days,
    [property: JsonPropertyName("last_visit_at")] DateTimeOffset? LastVisitAt);

public sealed record AdminAwardAnalyticsSummary(
    [property: JsonPropertyName("oortjies_clicked")] int OortjiesClicked,
    [property: JsonPropertyName("oortjies_clicked_today")] int OortjiesClickedToday,
    [property: JsonPropertyName("oortjies_clicked_last_30_days")] int OortjiesClickedLast30Days,
    [property: JsonPropertyName("unique_subscribers")] int UniqueSubscribers,
    [property: JsonPropertyName("last_oortjies_clicked_at")] DateTimeOffset? LastOortjiesClickedAt);

public sealed record AdminAnalyticsSnapshot(
    [property: JsonPropertyName("generated_at")] DateTimeOffset? GeneratedAt,
    [property: JsonPropertyName("story_summary")] AdminStoryAnalyticsSummary StorySummary,
    [property: JsonPropertyName("daily_activity")] IReadOnlyList<AdminAnalyticsDailyActivityPoint> DailyActivity,
    [property: JsonPropertyName("top_stories")] IReadOnlyList<AdminAnalyticsTopStoryRecord> TopStories,
    [property: JsonPropertyName("top_completion_stories")] IReadOnlyList<AdminAnalyticsTopCompletionStoryRecord> TopCompletionStories,
    [property: JsonPropertyName("story_analytics")] IReadOnlyList<AdminAnalyticsStoryDetailRecord> StoryAnalytics,
    [property: JsonPropertyName("character_summary")] AdminCharacterAnalyticsSummary CharacterSummary,
    [property: JsonPropertyName("top_characters")] IReadOnlyList<AdminAnalyticsTopCharacterRecord> TopCharacters,
    [property: JsonPropertyName("resource_download_summary")] AdminAnalyticsResourceDownloadSummary ResourceDownloadSummary,
    [property: JsonPropertyName("blog_visit_summary")] AdminAnalyticsBlogVisitSummary BlogVisitSummary,
    [property: JsonPropertyName("award_summary")] AdminAwardAnalyticsSummary? AwardSummary)
{
    public static AdminAnalyticsSnapshot Empty { get; } = new(
        GeneratedAt: null,
        StorySummary: new AdminStoryAnalyticsSummary(
            TotalViews: 0,
            UniqueViewers: 0,
            UniqueViewedStories: 0,
            LastViewAt: null,
            TotalListenEvents: 0,
            UniqueListeners: 0,
            UniqueListenedStories: 0,
            TotalListenSessions: 0,
            TotalListenedSeconds: 0,
            AverageListenedSecondsPerSession: 0,
            LastListenAt: null,
            TotalFavorites: 0,
            UniqueFavoriters: 0,
            LastFavoriteAt: null),
        DailyActivity: [],
        TopStories: [],
        TopCompletionStories: [],
        StoryAnalytics: [],
        CharacterSummary: new AdminCharacterAnalyticsSummary(
            TotalAudioPlays: 0,
            UniqueSubscribers: 0,
            UniqueCharacters: 0,
            LastAudioPlayAt: null),
        TopCharacters: [],
        ResourceDownloadSummary: new AdminAnalyticsResourceDownloadSummary(
            TotalDownloads: 0,
            DownloadsLast30Days: 0,
            LastDownloadAt: null,
            Items: []),
        BlogVisitSummary: new AdminAnalyticsBlogVisitSummary(
            TotalVisits: 0,
            VisitsLast30Days: 0,
            PostVisits: 0,
            LastVisitAt: null,
            Pages: []),
        AwardSummary: new AdminAwardAnalyticsSummary(
            OortjiesClicked: 0,
            OortjiesClickedToday: 0,
            OortjiesClickedLast30Days: 0,
            UniqueSubscribers: 0,
            LastOortjiesClickedAt: null));
}

public sealed record AdminSubscriberReportsSnapshot(
    IReadOnlyList<AdminMembershipStatsMetric> MembershipStats,
    IReadOnlyList<AdminSubscriberTrendMetric> MembershipTrend,
    IReadOnlyList<AdminTierDistributionMetric> ActiveMembersPerLevel,
    IReadOnlyList<AdminSubscriberMembershipDetailRecord> MembershipDetails,
    IReadOnlyList<AdminSubscriberMembershipDetailRecord> SignupDetails,
    IReadOnlyList<AdminRecurringRevenueMetric> RecurringRevenue,
    IReadOnlyList<AdminSalesRevenueMetric> SalesAndRevenue,
    IReadOnlyList<AdminSalesRevenueDetailRecord> SalesDetails,
    IReadOnlyList<AdminRecoveryMetric> AbandonedCartRecoveries,
    IReadOnlyList<AdminRecoveredRevenueDetailRecord> RecoveredRevenueDetails,
    IReadOnlyList<AdminVisitsViewsLoginsMetric> VisitsViewsAndLogins,
    AdminCancellationSurveyOverview CancellationSurveyOverview,
    IReadOnlyList<AdminCancellationSurveyReasonMetric> CancellationSurveyReasons,
    IReadOnlyList<AdminCancellationSurveyResponseRecord> CancellationSurveyResponses)
{
    public IReadOnlyList<PaidAccessPeriod> PaidHistory { get; init; } = [];
    public IReadOnlyList<AdminRecoveredSubscriberDetailRecord> RecoveredSubscriberDetails { get; init; } = [];

    public static AdminSubscriberReportsSnapshot Empty { get; } = new(
        MembershipStats: [],
        MembershipTrend: [],
        ActiveMembersPerLevel: [],
        MembershipDetails: [],
        SignupDetails: [],
        RecurringRevenue: [],
        SalesAndRevenue: [],
        SalesDetails: [],
        AbandonedCartRecoveries: [],
        RecoveredRevenueDetails: [],
        VisitsViewsAndLogins: [],
        CancellationSurveyOverview: new AdminCancellationSurveyOverview(0, 0, 0, 0m, null, 0),
        CancellationSurveyReasons: [],
        CancellationSurveyResponses: []);
}

public sealed record AdminMembershipStatsMetric(
    string PeriodKey,
    int Signups,
    int Cancellations);

public sealed record AdminSubscriberTrendMetric(
    string PeriodType,
    string PeriodKey,
    string PeriodLabel,
    int Signups,
    int Cancellations);

public sealed record AdminTierDistributionMetric(
    string PeriodKey,
    string TierCode,
    string TierName,
    int ActiveMembers,
    decimal Percentage);

public sealed record AdminSubscriberMembershipDetailRecord(
    Guid SubscriberId,
    string Email,
    string DisplayName,
    string TierCode,
    string TierName,
    string Provider,
    string SourceSystem,
    string Status,
    DateTimeOffset SubscribedAt,
    DateTimeOffset? CancelledAt);

public sealed record AdminRecoveredSubscriberDetailRecord(
    Guid SubscriberId,
    string Email,
    string DisplayName,
    string TierCode,
    string TierName,
    string Provider,
    DateTimeOffset RecoveredAt);

public sealed record AdminRecurringRevenueMetric(
    string SegmentKey,
    string SegmentName,
    int ActiveSubscriptions,
    decimal BillingAmountZar,
    decimal MonthlyRecurringRevenueZar,
    decimal AnnualRecurringRevenueZar,
    int ActualActiveSubscriptions,
    decimal ActualMonthlyRecurringRevenueZar,
    decimal ActualAnnualRecurringRevenueZar,
    int AttentionSubscriptions);

public sealed record AdminSalesRevenueMetric(
    string PeriodKey,
    int SalesCount,
    decimal RevenueZar);

public sealed record AdminSalesRevenueDetailRecord(
    DateTimeOffset SoldAt,
    decimal RevenueZar,
    string Email,
    string TierCode,
    string TierName,
    string Provider,
    string SourceSystem,
    string Reference,
    string Status,
    string AmountSource);

public sealed record AdminRecoveryMetric(
    string PeriodKey,
    decimal RecoveredRevenueZar,
    int RecoveredOrders,
    int RecoveryAttempts);

public sealed record AdminRecoveredRevenueDetailRecord(
    DateTimeOffset RecoveredAt,
    decimal RevenueZar,
    string RecoverySource,
    string Email,
    string DisplayName,
    string TierCode,
    string TierName,
    string Provider,
    string SubscriptionStatus,
    DateTimeOffset? NextPaymentAt,
    string NextPaymentSource,
    string Reference);

public sealed record AdminVisitsViewsLoginsMetric(
    string PeriodKey,
    int Visits,
    int Views,
    int Logins);

public sealed record AdminCancellationSurveyOverview(
    int TotalResponses,
    int SubmittedResponses,
    int SkippedResponses,
    decimal ResponseRatePercent,
    string? TopReasonCode,
    int TopReasonCount);

public sealed record AdminCancellationSurveyReasonMetric(
    string ReasonCode,
    int ResponseCount,
    decimal PercentageOfSubmitted);

public sealed record AdminCancellationSurveyResponseRecord(
    DateTimeOffset CreatedAt,
    Guid SubscriberId,
    string Email,
    string DisplayName,
    string TierCode,
    string TierName,
    string Provider,
    string FeedbackStatus,
    string? ReasonCode,
    string? Note);

public sealed record AdminResourceTypeRecord(
    Guid ResourceTypeId,
    string Slug,
    string Name,
    string? Description,
    int SortOrder,
    bool IsEnabled,
    int DocumentCount,
    DateTimeOffset? UpdatedAt);

public sealed record AdminResourceTypeUpdateRequest(
    Guid? ResourceTypeId,
    string Slug,
    string Name,
    string? Description,
    int SortOrder,
    bool IsEnabled);

public sealed record AdminResourceDocumentRecord(
    Guid ResourceDocumentId,
    Guid ResourceTypeId,
    string Slug,
    string Title,
    string? Description,
    string FileName,
    string ContentType,
    long SizeBytes,
    string StorageProvider,
    string StorageBucket,
    string StorageObjectKey,
    string? PreviewImageContentType,
    string? PreviewImageBucket,
    string? PreviewImageObjectKey,
    string? RequiredTierCode,
    int SortOrder,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset DocumentUpdatedAt,
    DateTimeOffset? UpdatedAt);

public sealed record AdminResourceDocumentCreateRequest(
    Guid ResourceTypeId,
    string Slug,
    string Title,
    string? Description,
    string FileName,
    string ContentType,
    long SizeBytes,
    string StorageProvider,
    string StorageBucket,
    string StorageObjectKey,
    string PreviewImageContentType,
    string PreviewImageBucket,
    string PreviewImageObjectKey,
    string? RequiredTierCode,
    int SortOrder,
    bool IsEnabled);

public sealed record AdminResourceDocumentUpdateRequest(
    Guid ResourceDocumentId,
    string Slug,
    string Title,
    string? Description,
    string? RequiredTierCode,
    int SortOrder,
    bool IsEnabled);

public sealed record AdminResourceDocumentAccessTierUpdateRequest(
    Guid ResourceDocumentId,
    string? RequiredTierCode);
