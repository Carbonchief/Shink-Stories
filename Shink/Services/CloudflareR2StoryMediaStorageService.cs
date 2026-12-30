using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace Shink.Services;

public sealed class CloudflareR2StoryMediaStorageService(
    IOptions<CloudflareR2Options> options,
    ILogger<CloudflareR2StoryMediaStorageService> logger) : IStoryMediaStorageService, IDisposable
{
    private readonly CloudflareR2Options _options = options.Value;
    private readonly ILogger<CloudflareR2StoryMediaStorageService> _logger = logger;
    private IAmazonS3? _client;

    private string PublicBucket => _options.BucketName.Trim();
    private string PrivateBucket
    {
        get
        {
            var bucket = _options.PrivateMediaBucketName.Trim();
            if (string.IsNullOrEmpty(bucket) || string.Equals(bucket, PublicBucket, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Configure a separate private R2 media bucket before uploading story media.");
            }

            return bucket;
        }
    }

    public Task<DirectStoryMediaUpload> CreateAudioDirectUploadAsync(
        string slug,
        string fileName,
        string? contentType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveAudioContentType(contentType, fileName);
        var objectKey = BuildObjectKey(
            "uploaded/stories/audio",
            normalizedSlug,
            "audio",
            fileName,
            normalizedContentType);

        return Task.FromResult(BuildDirectUpload(objectKey, normalizedContentType, includePublicUrl: false));
    }

    public Task<DirectStoryMediaUpload> CreateImageDirectUploadAsync(
        string slug,
        StoryImageKind kind,
        string fileName,
        string? contentType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveImageContentType(contentType, fileName);
        var suffix = ResolveImageSuffix(kind);
        var objectKey = BuildObjectKey(
            "uploaded/stories/images",
            normalizedSlug,
            suffix,
            fileName,
            normalizedContentType);

        return Task.FromResult(BuildDirectUpload(objectKey, normalizedContentType, includePublicUrl: true));
    }

    public Task<DirectStoryMediaUpload> CreateVideoDirectUploadAsync(
        string slug,
        string fileName,
        string? contentType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveVideoContentType(contentType, fileName);
        var objectKey = BuildObjectKey(
            "uploaded/stories/video",
            normalizedSlug,
            "video",
            fileName,
            normalizedContentType);

        return Task.FromResult(BuildDirectUpload(objectKey, normalizedContentType, includePublicUrl: false));
    }

    public Task<DirectStoryMediaUpload> CreatePublicBlogVideoUploadAsync(
        string slug,
        string fileName,
        string? contentType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveVideoContentType(contentType, fileName);
        var objectKey = BuildObjectKey(
            "uploaded/blog/video",
            normalizedSlug,
            "video",
            fileName,
            normalizedContentType);

        return Task.FromResult(BuildDirectUpload(objectKey, normalizedContentType, includePublicUrl: true));
    }

    public Task<Uri?> CreateAudioReadUrlAsync(
        string? bucket,
        string objectKey,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
        => CreateReadUrlAsync(bucket, objectKey, lifetime);

    public Task<Uri?> CreateVideoReadUrlAsync(
        string? bucket,
        string objectKey,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
        => CreateReadUrlAsync(bucket, objectKey, lifetime);

    private Task<Uri?> CreateReadUrlAsync(
        string? bucket,
        string objectKey,
        TimeSpan lifetime)
    {
        // Presigning is local and cheap; media preload aborts should not surface as endpoint exceptions.
        EnsureUploadConfigured();

        if (!TryNormalizeReadObjectKey(bucket, objectKey, out var normalizedObjectKey))
        {
            return Task.FromResult<Uri?>(null);
        }

        var request = new GetPreSignedUrlRequest
        {
            // Legacy rows contain a bucket name, a public host, or no bucket (character clips).
            // Once cut over, always sign the verified private copy. Never retry a public URL.
            BucketName = string.IsNullOrWhiteSpace(_options.PrivateMediaBucketName)
                ? ResolveReadBucketName(bucket)
                : PrivateBucket,
            Key = normalizedObjectKey,
            Verb = HttpVerb.GET,
            Protocol = Protocol.HTTPS,
            Expires = DateTime.UtcNow.Add(NormalizeReadUrlLifetime(lifetime))
        };

        var readUrl = GetClient().GetPreSignedURL(request);
        if (!Uri.TryCreate(readUrl, UriKind.Absolute, out var signedUri) ||
            signedUri is null ||
            !string.Equals(signedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<Uri?>(null);
        }

        return Task.FromResult<Uri?>(signedUri);
    }

    public async Task<UploadedStoryAudio> UploadAudioAsync(
        string slug,
        string fileName,
        string? contentType,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveAudioContentType(contentType, fileName);
        var objectKey = BuildObjectKey(
            "uploaded/stories/audio",
            normalizedSlug,
            "audio",
            fileName,
            normalizedContentType);

        await UploadObjectAsync(PrivateBucket, objectKey, normalizedContentType, content, cancellationToken);

        return new UploadedStoryAudio(
            Bucket: PrivateBucket,
            ObjectKey: objectKey,
            ContentType: normalizedContentType);
    }

    public async Task<UploadedStoryVideo> UploadVideoAsync(
        string slug,
        string fileName,
        string? contentType,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveVideoContentType(contentType, fileName);
        var objectKey = BuildObjectKey(
            "uploaded/stories/video",
            normalizedSlug,
            "video",
            fileName,
            normalizedContentType);

        await UploadObjectAsync(PrivateBucket, objectKey, normalizedContentType, content, cancellationToken);

        return new UploadedStoryVideo(
            Bucket: PrivateBucket,
            ObjectKey: objectKey,
            ContentType: normalizedContentType);
    }

    public async Task<UploadedStoryImage> UploadImageAsync(
        string slug,
        StoryImageKind kind,
        string fileName,
        string? contentType,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var normalizedSlug = NormalizeSlug(slug);
        var normalizedContentType = ResolveImageContentType(contentType, fileName);
        var suffix = ResolveImageSuffix(kind);
        var objectKey = BuildObjectKey(
            "uploaded/stories/images",
            normalizedSlug,
            suffix,
            fileName,
            normalizedContentType);

        await UploadObjectAsync(PublicBucket, objectKey, normalizedContentType, content, cancellationToken);

        return new UploadedStoryImage(
            ObjectKey: objectKey,
            PublicUrl: BuildPublicObjectUrl(objectKey),
            ContentType: normalizedContentType);
    }

    public Task DeleteObjectIfExistsAsync(string objectKey, CancellationToken cancellationToken = default) =>
        DeleteObjectAsync(PublicBucket, objectKey, cancellationToken);

    public Task DeleteStoryMediaIfExistsAsync(string objectKey, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(_options.PrivateMediaBucketName)
            ? Task.CompletedTask
            : DeleteObjectAsync(PrivateBucket, objectKey, cancellationToken);

    private async Task DeleteObjectAsync(string bucket, string objectKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(objectKey) || !IsUploadConfigured())
        {
            return;
        }

        try
        {
            var request = new DeleteObjectRequest
            {
                BucketName = bucket,
                Key = objectKey.Trim()
            };

            await GetClient().DeleteObjectAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is AmazonS3Exception or HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(exception, "Failed to delete R2 object {ObjectKey}.", objectKey);
        }
    }

    public void Dispose()
    {
        _client?.Dispose();
    }

    private async Task UploadObjectAsync(
        string bucket,
        string objectKey,
        string contentType,
        Stream content,
        CancellationToken cancellationToken)
    {
        EnsureUploadConfigured();

        var tempFilePath = Path.Combine(Path.GetTempPath(), $"shink-upload-{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var tempFileStream = File.Create(tempFilePath))
            {
                await content.CopyToAsync(tempFileStream, cancellationToken);
            }

            var request = new PutObjectRequest
            {
                BucketName = bucket,
                Key = objectKey,
                FilePath = tempFilePath,
                ContentType = contentType,
                DisablePayloadSigning = true,
                DisableDefaultChecksumValidation = true,
                UseChunkEncoding = false
            };

            await GetClient().PutObjectAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is AmazonS3Exception or HttpRequestException or TaskCanceledException or IOException)
        {
            _logger.LogError(exception, "Failed to upload R2 object {ObjectKey}.", objectKey);
            throw;
        }
        finally
        {
            try
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
            catch (IOException exception)
            {
                _logger.LogWarning(exception, "Failed to clean up temporary upload file {Path}.", tempFilePath);
            }
        }
    }

    private IAmazonS3 GetClient()
    {
        EnsureUploadConfigured();

        _client ??= new AmazonS3Client(
            new BasicAWSCredentials(_options.AccessKeyId.Trim(), _options.SecretAccessKey.Trim()),
            new AmazonS3Config
            {
                ServiceURL = $"https://{_options.AccountId.Trim()}.r2.cloudflarestorage.com",
                ForcePathStyle = true,
                AuthenticationRegion = "auto",
                // R2 rejects AWS SDK v4's optional checksum trailer mode.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            });

        return _client;
    }

    private void EnsureUploadConfigured()
    {
        if (IsUploadConfigured())
        {
            return;
        }

        throw new InvalidOperationException("Cloudflare R2 is not fully configured for admin uploads.");
    }

    private bool IsUploadConfigured() =>
        !string.IsNullOrWhiteSpace(_options.AccountId) &&
        !string.IsNullOrWhiteSpace(_options.BucketName) &&
        !string.IsNullOrWhiteSpace(_options.AccessKeyId) &&
        !string.IsNullOrWhiteSpace(_options.SecretAccessKey);

    private string ResolveReadBucketName(string? bucket)
    {
        var configuredBucket = _options.BucketName.Trim();
        if (string.IsNullOrWhiteSpace(bucket))
        {
            return configuredBucket;
        }

        var candidate = bucket.Trim();
        if (string.Equals(candidate, configuredBucket, StringComparison.Ordinal))
        {
            return configuredBucket;
        }

        if (candidate.Contains("://", StringComparison.Ordinal) ||
            candidate.Contains('/', StringComparison.Ordinal) ||
            candidate.Contains('\\', StringComparison.Ordinal) ||
            candidate.Contains('.', StringComparison.Ordinal))
        {
            return configuredBucket;
        }

        return candidate;
    }

    private bool TryNormalizeReadObjectKey(string? bucket, string objectKey, out string normalizedObjectKey)
    {
        normalizedObjectKey = string.Empty;
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return false;
        }

        var candidate = objectKey.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var absoluteUri) &&
            absoluteUri is not null)
        {
            if (!TryExtractAllowedReadObjectKey(absoluteUri, bucket, out candidate))
            {
                return false;
            }
        }

        return TryNormalizeObjectKey(candidate, out normalizedObjectKey);
    }

    private bool TryExtractAllowedReadObjectKey(Uri absoluteUri, string? bucket, out string objectKey)
    {
        objectKey = string.Empty;
        if (!string.Equals(absoluteUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var configuredBucket = ResolveReadBucketName(bucket);
        var accountHost = $"{_options.AccountId.Trim()}.r2.cloudflarestorage.com";
        var isPathStyleS3ApiHost = string.Equals(absoluteUri.Host, accountHost, StringComparison.OrdinalIgnoreCase);
        var isVirtualHostedS3ApiHost = string.Equals(
            absoluteUri.Host,
            $"{configuredBucket}.{accountHost}",
            StringComparison.OrdinalIgnoreCase);
        var isAllowedPublicHost = IsAllowedPublicReadHost(absoluteUri.Host, bucket);
        if (!isPathStyleS3ApiHost && !isVirtualHostedS3ApiHost && !isAllowedPublicHost)
        {
            return false;
        }

        var path = Uri.UnescapeDataString(absoluteUri.AbsolutePath).TrimStart('/');
        if (isPathStyleS3ApiHost &&
            path.StartsWith($"{configuredBucket}/", StringComparison.Ordinal))
        {
            path = path[(configuredBucket.Length + 1)..];
        }

        objectKey = path;
        return true;
    }

    private bool IsAllowedPublicReadHost(string host, string? bucket)
    {
        if (TryBuildHttpsBaseUri(_options.PublicBaseUrl, out var configuredPublicBaseUri) &&
            string.Equals(host, configuredPublicBaseUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return TryBuildPublicReferenceUri(bucket, out var bucketPublicBaseUri) &&
               string.Equals(host, bucketPublicBaseUri.Host, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryNormalizeObjectKey(string objectKey, out string normalizedObjectKey)
    {
        normalizedObjectKey = string.Empty;

        var normalizedPath = objectKey
            .Replace('\\', '/')
            .Trim()
            .TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return false;
        }

        var segments = normalizedPath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Any(segment =>
                string.Equals(segment, ".", StringComparison.Ordinal) ||
                string.Equals(segment, "..", StringComparison.Ordinal)))
        {
            return false;
        }

        normalizedObjectKey = string.Join('/', segments);
        return !string.IsNullOrWhiteSpace(normalizedObjectKey);
    }

    private static bool TryBuildPublicReferenceUri(string? value, out Uri publicBaseUri)
    {
        publicBaseUri = default!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal) &&
            !candidate.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        return TryBuildHttpsBaseUri(candidate, out publicBaseUri);
    }

    private static bool TryBuildHttpsBaseUri(string? value, out Uri publicBaseUri)
    {
        publicBaseUri = default!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            candidate = $"https://{candidate.TrimStart('/')}";
        }

        if (!candidate.EndsWith("/", StringComparison.Ordinal))
        {
            candidate = $"{candidate}/";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsedBaseUri) ||
            parsedBaseUri is null ||
            !string.Equals(parsedBaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(parsedBaseUri.Host))
        {
            return false;
        }

        publicBaseUri = parsedBaseUri;
        return true;
    }

    private static TimeSpan NormalizeReadUrlLifetime(TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero)
        {
            return TimeSpan.FromMinutes(10);
        }

        return lifetime > TimeSpan.FromDays(7)
            ? TimeSpan.FromDays(7)
            : lifetime;
    }

    private DirectStoryMediaUpload BuildDirectUpload(
        string objectKey,
        string contentType,
        bool includePublicUrl)
    {
        EnsureUploadConfigured();

        var bucket = includePublicUrl ? PublicBucket : PrivateBucket;
        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            Protocol = Protocol.HTTPS,
            ContentType = contentType,
            Expires = DateTime.UtcNow.AddMinutes(10)
        };

        var uploadUrl = GetClient().GetPreSignedURL(request);
        return new DirectStoryMediaUpload(
            Bucket: bucket,
            ObjectKey: objectKey,
            ContentType: contentType,
            PublicUrl: includePublicUrl ? BuildPublicObjectUrl(objectKey) : null,
            UploadUrl: uploadUrl,
            Method: "PUT");
    }

    private string BuildPublicObjectUrl(string objectKey)
    {
        if (!TryBuildHttpsBaseUri(_options.PublicBaseUrl, out var baseUri))
        {
            throw new InvalidOperationException("Cloudflare R2 is not fully configured for admin uploads.");
        }

        var escapedSegments = objectKey
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);

        return new Uri(baseUri, string.Join('/', escapedSegments)).AbsoluteUri;
    }

    private static string BuildObjectKey(
        string prefix,
        string slug,
        string suffix,
        string fileName,
        string contentType)
    {
        var extension = ResolveExtension(fileName, contentType);
        var timestamp = DateTimeOffset.UtcNow;
        return $"{prefix}/{timestamp:yyyy}/{timestamp:MM}/{slug}-{suffix}-{timestamp:yyyyMMddHHmmss}-{Guid.NewGuid():N}{extension}";
    }

    private static string ResolveAudioContentType(string? contentType, string fileName)
    {
        var normalized = NormalizeContentType(contentType);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized switch
            {
                "audio/mpeg" or "audio/mp3" => "audio/mpeg",
                "audio/mp4" or "audio/x-m4a" => "audio/mp4",
                "audio/wav" or "audio/x-wav" or "audio/wave" => "audio/wav",
                "audio/ogg" => "audio/ogg",
                _ => Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
                {
                    ".mp3" or ".mpeg" => "audio/mpeg",
                    ".m4a" => "audio/mp4",
                    ".wav" => "audio/wav",
                    ".ogg" => "audio/ogg",
                    _ => throw new InvalidOperationException("Unsupported audio file type. Use MP3, M4A, WAV, or OGG.")
                }
            };
        }

        return Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
        {
            ".mp3" or ".mpeg" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            _ => throw new InvalidOperationException("Unsupported audio file type. Use MP3, M4A, WAV, or OGG.")
        };
    }

    private static string ResolveImageContentType(string? contentType, string fileName)
    {
        var normalized = NormalizeContentType(contentType);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized switch
            {
                "image/jpeg" or "image/jpg" => "image/jpeg",
                "image/png" => "image/png",
                "image/webp" => "image/webp",
                _ => Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    _ => throw new InvalidOperationException("Unsupported image file type. Use JPG, PNG, or WEBP.")
                }
            };
        }

        return Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => throw new InvalidOperationException("Unsupported image file type. Use JPG, PNG, or WEBP.")
        };
    }

    private static string ResolveVideoContentType(string? contentType, string fileName)
    {
        var normalized = NormalizeContentType(contentType);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized switch
            {
                "video/mp4" => "video/mp4",
                "video/webm" => "video/webm",
                _ => Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
                {
                    ".mp4" => "video/mp4",
                    ".webm" => "video/webm",
                    _ => throw new InvalidOperationException("Unsupported video file type. Use MP4 or WEBM.")
                }
            };
        }

        return Path.GetExtension(fileName).Trim().ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            _ => throw new InvalidOperationException("Unsupported video file type. Use MP4 or WEBM.")
        };
    }

    private static string ResolveImageSuffix(StoryImageKind kind) =>
        kind switch
        {
            StoryImageKind.Thumbnail => "thumbnail",
            StoryImageKind.Inline => "inline",
            _ => "cover"
        };

    private static string ResolveExtension(string fileName, string contentType)
    {
        var extension = Path.GetExtension(fileName).Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(extension))
        {
            return extension;
        }

        return NormalizeContentType(contentType) switch
        {
            "audio/mpeg" => ".mp3",
            "audio/mp4" => ".m4a",
            "audio/wav" => ".wav",
            "audio/ogg" => ".ogg",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            _ => ".bin"
        };
    }

    private static string NormalizeSlug(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            throw new InvalidOperationException("Story slug is required for media uploads.");
        }

        return slug.Trim().ToLowerInvariant();
    }

    private static string NormalizeContentType(string? contentType) =>
        string.IsNullOrWhiteSpace(contentType)
            ? string.Empty
            : contentType.Trim().ToLowerInvariant();
}
