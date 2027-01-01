namespace Shink.Services;

public interface ISubscriptionLedgerService
{
    Task<SubscriptionPersistResult> RecordPayFastEventAsync(IFormCollection formCollection, CancellationToken cancellationToken = default);
    Task ReconcilePayFastRenewalsAsync(CancellationToken cancellationToken = default);
    Task RecordPayFastWebhookFailureAsync(IFormCollection? formCollection, string failureStage, string errorMessage, CancellationToken cancellationToken = default);
    Task<SubscriptionPersistResult> RecordPaystackEventAsync(string payloadJson, CancellationToken cancellationToken = default);
    Task<SubscriptionPersistResult> RecordRecoveredPaystackEventAsync(string payloadJson, CancellationToken cancellationToken = default);
    Task RecordPaystackWebhookFailureAsync(string? payloadJson, string failureStage, string errorMessage, CancellationToken cancellationToken = default);
    Task<SubscriptionPersistResult> RecordVerifiedStoreSubscriptionAsync(
        string? email,
        string provider,
        string productId,
        string providerPaymentId,
        string? providerTransactionId,
        string? providerToken,
        DateTimeOffset subscribedAtUtc,
        DateTimeOffset? nextRenewalAtUtc,
        CancellationToken cancellationToken = default);
    Task<PaystackAuthorizationRetryAttemptResult> RetryDueRecoveryAsync(string subscriptionId, string recoveryId, string email, string code, CancellationToken cancellationToken = default);
    Task ProcessExpiredPaymentRecoveriesAsync(CancellationToken cancellationToken = default);
    Task ProcessPendingPaystackCardUpdatesAsync(CancellationToken cancellationToken = default);
    Task<bool> HasActivePaidSubscriptionAsync(string? email, CancellationToken cancellationToken = default);
    Task<bool> HasActiveSubscriptionForTierAsync(string? email, string? tierCode, CancellationToken cancellationToken = default);
    Task<bool> HasBillablePaidSubscriptionAsync(string? email, CancellationToken cancellationToken = default);
    Task<bool> HasBillableSubscriptionForTierAsync(string? email, string? tierCode, CancellationToken cancellationToken = default);
    Task<SubscriptionCheckoutAssessment> AssessSubscriptionCheckoutAsync(
        string? email,
        string? targetTierCode,
        CancellationToken cancellationToken = default);
    Task<bool> HasPendingPaystackRepairForTierAsync(string? email, string? tierCode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetActiveTierCodesAsync(string? email, CancellationToken cancellationToken = default);
    Task<CurrentPaidSubscription?> GetCurrentPaidSubscriptionAsync(string? email, CancellationToken cancellationToken = default);
    Task<PaidSubscriptionAttention> GetPaidSubscriptionAttentionAsync(string? email, CancellationToken cancellationToken = default);
    Task<SubscriptionPlanChangeResult> ChangePaidSubscriptionPlanAsync(
        string? email,
        string? targetPlanSlug,
        CancellationToken cancellationToken = default);
    Task<SubscriptionCardUpdateLinkResult> CreatePaystackCardUpdateLinkAsync(string? email, CancellationToken cancellationToken = default);
    Task<SubscriptionRepairResult> RetryCustomerPaymentAsync(string email, CustomerPaymentRecovery offer, CancellationToken cancellationToken = default);
    Task<SubscriptionCardUpdateLinkResult> CreatePaystackCheckoutRecoveryLinkAsync(string? email, CancellationToken cancellationToken = default);
    Task<SubscriptionRepairResult> TryRepairPaidSubscriptionAsync(string? email, CancellationToken cancellationToken = default);
    Task<SubscriptionFreeTierTransferResult> TransferPaidSubscriptionToGratisAsync(string? email, CancellationToken cancellationToken = default);
    Task<SubscriptionCancelResult> CancelPaidSubscriptionAsync(
        string? email,
        SubscriptionCancellationFeedbackInput? feedback = null,
        CancellationToken cancellationToken = default);
    Task<AccountClosureResult> CloseAccountAsync(string? email, CancellationToken cancellationToken = default);
    Task<AccountDataDeletionResult> DeleteAccountDataAsync(string? email, CancellationToken cancellationToken = default);
    Task<bool> RecordFirstLuisterVisitAsync(string email, Guid visitId, CancellationToken cancellationToken = default);
    Task<SubscriberProfile?> GetSubscriberProfileAsync(string? email, CancellationToken cancellationToken = default);
    Task<bool> UpsertSubscriberProfileAsync(
        string? email,
        string? firstName,
        string? lastName,
        string? displayName,
        string? mobileNumber,
        string? profileImageUrl = null,
        string? profileImageObjectKey = null,
        string? profileImageContentType = null,
        CancellationToken cancellationToken = default);
    Task<bool> EnsureGratisAccessAsync(
        string? email,
        string? firstName,
        string? lastName,
        string? displayName,
        string? mobileNumber,
        string? profileImageUrl = null,
        string? profileImageObjectKey = null,
        string? profileImageContentType = null,
        CancellationToken cancellationToken = default);
    Task<bool> UpdateSubscriberLastLoginAsync(
        string? email,
        DateTimeOffset lastLoginAtUtc,
        CancellationToken cancellationToken = default);
    Task<SubscriptionCodeSignupPreviewResult> PreviewSignupDiscountCodeAsync(
        string? code,
        string? selectedTierCode,
        CancellationToken cancellationToken = default);
    Task ProcessPaystackAuthorizationScheduleAsync(CancellationToken cancellationToken = default);
    Task ProcessSubscriptionPaymentPausesAsync(CancellationToken cancellationToken = default);
    Task<SubscriptionCodeApplicationResult> ApplySignupDiscountCodeAsync(
        string? email,
        string? code,
        string? selectedTierCode,
        CancellationToken cancellationToken = default);
    Task<SubscriberEmailChangeResult> ChangeSubscriberEmailAsync(
        string? currentEmail,
        string? newEmail,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionPersistResult(
    bool IsSuccess, string? ErrorMessage = null, string? SubscriptionId = null,
    bool IsCardVerification = false, bool IsDeferred = false, string? PendingReason = null);
public sealed record CurrentPaidSubscription(
    string SubscriptionId,
    string TierCode,
    string? Provider,
    DateTimeOffset? NextRenewalAtUtc,
    DateTimeOffset? CancelledAtUtc,
    bool IsCancellationScheduled);
public sealed record PaidSubscriptionAttention(
    bool RequiresAttention,
    string? Reason = null,
    string? SubscriptionId = null,
    string? TierCode = null,
    string? PlanSlug = null,
    string? Provider = null,
    bool CanAttemptAutomaticRetry = false);
public sealed record SubscriptionPlanChangeResult(
    bool IsSuccess,
    string? PlanSlug = null,
    string? ChangeType = null,
    DateTimeOffset? EffectiveAtUtc = null,
    decimal? ChargedAmountZar = null,
    string? ErrorMessage = null,
    bool IsPending = false,
    string? ResolutionStatus = null);
public sealed record SubscriptionCheckoutAssessment(
    string TransitionKind,
    string? CurrentProvider = null,
    string? CurrentTierCode = null,
    DateTimeOffset? CurrentAccessEndsAtUtc = null,
    bool CanAutomaticallyCancelCurrentProvider = false)
{
    public CustomerPaymentRecovery? CustomerRecovery { get; init; }
    internal string? PaystackRecoverySubscriptionCode { get; init; }
}
public sealed record CustomerPaymentRecovery(string SubscriptionId, string RecoveryId, decimal AmountZar,
    string? PreviousReference, bool AwaitingPayment, bool CanUseSavedCard)
{
    internal bool CardExpired { get; init; }
}

public static class SubscriptionCheckoutTransitionKinds
{
    public const string NewCheckout = "new-checkout";
    public const string PlanChange = "plan-change";
    public const string FreeAccess = "free-access";
    public const string PayFastConversion = "payfast-conversion";
    public const string ProviderConversion = "provider-conversion";
    public const string LegacyPaystack = "legacy-paystack";
    public const string CustomerPaymentRetry = "customer-payment-retry";
    public const string PaystackRecoveryRequired = "paystack-recovery-required";
    public const string BillingVerificationRequired = "billing-verification-required";
    public const string BillingStatusUncertain = "billing-status-uncertain";
    public const string AccountClosed = "account-closed";

    public static bool BlocksCheckout(string? transitionKind) =>
        transitionKind?.Trim().ToLowerInvariant() is CustomerPaymentRetry or PaystackRecoveryRequired or BillingVerificationRequired or AccountClosed;
}
public sealed record SubscriptionCardUpdateLinkResult(bool IsSuccess, string? Link = null, string? ErrorMessage = null);
public sealed record SubscriptionRepairResult(
    bool IsRecovered,
    string? PlanSlug = null,
    string? ErrorMessage = null,
    bool IsPending = false);
public sealed record SubscriptionFreeTierTransferResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    int CancelledPaidSubscriptions = 0);
public sealed record SubscriptionCancelResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    DateTimeOffset? AccessEndsAtUtc = null,
    int CancelledSubscriptions = 0);
public sealed record SubscriptionCancellationFeedbackInput(
    string FeedbackStatus,
    string? ReasonCode = null,
    string? Note = null);
public sealed record AccountClosureResult(bool IsSuccess, string? ErrorMessage = null);
public sealed record AccountDataDeletionResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    string? ProfileImageObjectKey = null);
public sealed record SubscriberProfile(
    string Email,
    string? FirstName,
    string? LastName,
    string? DisplayName,
    string? MobileNumber,
    string? ProfileImageUrl,
    string? ProfileImageObjectKey,
    string? ProfileImageContentType)
{
    internal bool IsPersisted { get; init; } = true;

    // A null result means the lookup failed; a missing row has an explicit placeholder.
    internal static bool IsFirstSignIn(SubscriberProfile? profile) => profile is { IsPersisted: false };
}
public sealed record SubscriptionCodeSignupPreviewResult(
    bool IsValid,
    string? ErrorMessage = null,
    string? Message = null,
    string? ResolvedTierCode = null,
    string? ResolvedTierName = null,
    DateTimeOffset? AccessEndsAtUtc = null,
    DateTimeOffset? CodeExpiresAtUtc = null,
    bool BypassesPayment = false,
    string DiscountKind = SubscriptionDiscountKinds.FreeAccess,
    decimal? DiscountPercent = null,
    string DiscountDuration = SubscriptionDiscountDurations.Lifetime,
    int? DiscountPaymentCount = null,
    decimal? OriginalAmountZar = null,
    decimal? DiscountedAmountZar = null,
    string? DurationDescription = null,
    IReadOnlyList<SubscriptionCodeTierOption>? TierOptions = null);
public sealed record SubscriptionCodeTierOption(
    string TierCode,
    string DisplayName);
public sealed record SubscriptionCodeApplicationResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    string? TierCode = null,
    DateTimeOffset? AccessEndsAtUtc = null,
    bool PaymentPauseApplied = false,
    DateTimeOffset? PauseEndsAtUtc = null,
    DateTimeOffset? ResumeGraceEndsAtUtc = null);
public sealed record SubscriberEmailChangeResult(bool IsSuccess, string? ErrorMessage = null);

public static class SubscriptionDiscountKinds
{
    public const string FreeAccess = "free_access";
    public const string Percentage = "percentage";
}

public static class SubscriptionDiscountDurations
{
    public const string Lifetime = "lifetime";
    public const string FirstPayments = "first_payments";
}

public static class SubscriptionRecurringBillingModes
{
    public const string ProviderSubscription = "provider_subscription";
    public const string PaystackAuthorizationSchedule = "paystack_authorization_schedule";
}

public static class SubscriptionCancellationFeedbackStatuses
{
    public const string Submitted = "submitted";
    public const string Skipped = "skipped";
}

public static class SubscriptionCancellationReasonCodes
{
    public const string TooExpensive = "too_expensive";
    public const string NotUsingEnough = "not_using_enough";
    public const string ChildLostInterest = "child_lost_interest";
    public const string CouldNotFindRightStories = "could_not_find_right_stories";
    public const string TechnicalOrPaymentIssues = "technical_or_payment_issues";
    public const string Other = "other";
}
