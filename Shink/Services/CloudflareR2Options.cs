namespace Shink.Services;

public sealed class CloudflareR2Options
{
    public const string SectionName = "CloudflareR2";

    public string PublicBaseUrl { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string BucketName { get; set; } = string.Empty;
    // Enable only after the legacy media inventory has been copied and verified.
    public string PrivateMediaBucketName { get; set; } = string.Empty;
    public string AccessKeyId { get; set; } = string.Empty;
    public string SecretAccessKey { get; set; } = string.Empty;
}
