using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;

namespace backend.Services
{
    public sealed class R2StorageOptions
    {
        public string Provider { get; init; } = "R2";
        public string AccountId { get; init; } = string.Empty;
        public string Region { get; init; } = "auto";
        public string BucketName { get; init; } = string.Empty;
        public string AccessKeyId { get; init; } = string.Empty;
        public string SecretAccessKey { get; init; } = string.Empty;
        public string Endpoint { get; init; } = string.Empty;
    }

    public sealed class StorageConfigurationState
    {
        public string Provider { get; init; } = "Local";
        public bool IsR2Selected { get; init; }
        public bool IsCloudStorageSelected => IsR2Selected;
        public bool IsConfiguredAndValid { get; init; }
        public string? ErrorReason { get; init; }
    }

    public static class R2ConfigurationResolver
    {
        private static readonly Regex SafeAccountIdRegex = new("^[A-Za-z0-9_-]{4,128}$", RegexOptions.Compiled);
        private static readonly Regex SafeBucketRegex = new("^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$", RegexOptions.Compiled);
        private static readonly Regex SafeRegionRegex = new("^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$", RegexOptions.Compiled);

        private static string? GetFirstNonEmpty(
            Func<string, string, string, string?> getConfig,
            params (string SectionKey, string NestedEnvKey, string FlatEnvKey)[] candidates)
        {
            foreach (var (sec, nested, flat) in candidates)
            {
                var val = getConfig(sec, nested, flat);
                if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
            }
            return null;
        }

        public static (StorageConfigurationState State, R2StorageOptions? Options) Resolve(
            Func<string, string, string, string?> getConfig,
            bool isDevelopment)
        {
            string? providerRaw = getConfig("Storage:Provider", "Storage__Provider", "STORAGE_PROVIDER");
            string? accountId = GetFirstNonEmpty(getConfig,
                ("Storage:AccountId", "Storage__AccountId", "STORAGE_ACCOUNT_ID"),
                ("R2:AccountId", "R2__AccountId", "R2_ACCOUNT_ID"));
            string? regionRaw = GetFirstNonEmpty(getConfig,
                ("Storage:Region", "Storage__Region", "STORAGE_REGION"),
                ("R2:Region", "R2__Region", "R2_REGION"));
            string? bucketName = GetFirstNonEmpty(getConfig,
                ("Storage:BucketName", "Storage__BucketName", "STORAGE_BUCKET_NAME"),
                ("R2:BucketName", "R2__BucketName", "R2_BUCKET_NAME"));
            string? accessKeyId = GetFirstNonEmpty(getConfig,
                ("Storage:AccessKeyId", "Storage__AccessKeyId", "STORAGE_ACCESS_KEY_ID"),
                ("R2:AccessKeyId", "R2__AccessKeyId", "R2_ACCESS_KEY_ID"));
            string? secretAccessKey = GetFirstNonEmpty(getConfig,
                ("Storage:SecretAccessKey", "Storage__SecretAccessKey", "STORAGE_SECRET_ACCESS_KEY"),
                ("R2:SecretAccessKey", "R2__SecretAccessKey", "R2_SECRET_ACCESS_KEY"));
            string? endpointOverride = GetFirstNonEmpty(getConfig,
                ("Storage:Endpoint", "Storage__Endpoint", "STORAGE_ENDPOINT"),
                ("R2:Endpoint", "R2__Endpoint", "R2_ENDPOINT"));

            bool anyCloudFieldPresent = !string.IsNullOrWhiteSpace(accountId) ||
                                        !string.IsNullOrWhiteSpace(regionRaw) ||
                                        !string.IsNullOrWhiteSpace(bucketName) ||
                                        !string.IsNullOrWhiteSpace(accessKeyId) ||
                                        !string.IsNullOrWhiteSpace(secretAccessKey) ||
                                        !string.IsNullOrWhiteSpace(endpointOverride);

            bool wantsLocal = string.Equals(providerRaw, "Local", StringComparison.OrdinalIgnoreCase);
            bool wantsR2 = string.Equals(providerRaw, "R2", StringComparison.OrdinalIgnoreCase);
            bool wantsSupabase = string.Equals(providerRaw, "Supabase", StringComparison.OrdinalIgnoreCase);
            bool wantsS3 = string.Equals(providerRaw, "S3", StringComparison.OrdinalIgnoreCase);
            bool wantsRemote = wantsR2 || wantsSupabase || wantsS3;

            if (!string.IsNullOrWhiteSpace(providerRaw) && !wantsLocal && !wantsRemote)
            {
                return (new StorageConfigurationState
                {
                    Provider = providerRaw.Trim(),
                    IsR2Selected = !isDevelopment,
                    IsConfiguredAndValid = false,
                    ErrorReason = "Unsupported storage provider specified."
                }, null);
            }

            if (isDevelopment)
            {
                if (wantsLocal || (!wantsRemote && !anyCloudFieldPresent))
                {
                    return (new StorageConfigurationState
                    {
                        Provider = "Local",
                        IsR2Selected = false,
                        IsConfiguredAndValid = true
                    }, null);
                }
            }
            else
            {
                if (wantsLocal)
                {
                    return (new StorageConfigurationState
                    {
                        Provider = "Local",
                        IsR2Selected = false,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Local storage provider is not permitted in non-Development environments."
                    }, null);
                }
            }

            string effectiveProvider = wantsSupabase ? "Supabase"
                : wantsS3 ? "S3"
                : wantsR2 ? "R2"
                : !string.IsNullOrWhiteSpace(endpointOverride) &&
                  endpointOverride.Contains(".storage.supabase.co", StringComparison.OrdinalIgnoreCase) ? "Supabase"
                : !string.IsNullOrWhiteSpace(accountId) ? "R2"
                : !string.IsNullOrWhiteSpace(regionRaw) && !string.Equals(regionRaw, "auto", StringComparison.OrdinalIgnoreCase) ? "S3"
                : "R2";

            // Validate required object-storage bucket & credentials
            if (string.IsNullOrWhiteSpace(bucketName) ||
                string.IsNullOrWhiteSpace(accessKeyId) ||
                string.IsNullOrWhiteSpace(secretAccessKey))
            {
                return (new StorageConfigurationState
                {
                    Provider = effectiveProvider,
                    IsR2Selected = true,
                    IsConfiguredAndValid = false,
                    ErrorReason = "Required object storage credentials or bucket name are missing."
                }, null);
            }

            if (!SafeBucketRegex.IsMatch(bucketName))
            {
                return (new StorageConfigurationState
                {
                    Provider = effectiveProvider,
                    IsR2Selected = true,
                    IsConfiguredAndValid = false,
                    ErrorReason = "Configured object storage bucket name is invalid."
                }, null);
            }

            string resolvedEndpoint;
            if (!string.IsNullOrWhiteSpace(endpointOverride))
            {
                if (!Uri.TryCreate(endpointOverride, UriKind.Absolute, out var uri))
                {
                    return (new StorageConfigurationState
                    {
                        Provider = effectiveProvider,
                        IsR2Selected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Configured object storage endpoint is not a valid absolute URI."
                    }, null);
                }

                bool isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
                bool isDevLoopbackHttp = isDevelopment &&
                                         string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                                         (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                                          uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase));

                if (!isHttps && !isDevLoopbackHttp)
                {
                    return (new StorageConfigurationState
                    {
                        Provider = effectiveProvider,
                        IsR2Selected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Object storage endpoint must use HTTPS in non-Development environments."
                    }, null);
                }

                resolvedEndpoint = endpointOverride.TrimEnd('/');
            }
            else if (effectiveProvider == "R2" && !string.IsNullOrWhiteSpace(accountId))
            {
                if (!SafeAccountIdRegex.IsMatch(accountId))
                {
                    return (new StorageConfigurationState
                    {
                        Provider = effectiveProvider,
                        IsR2Selected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Configured R2 account ID contains invalid characters."
                    }, null);
                }

                resolvedEndpoint = $"https://{accountId}.r2.cloudflarestorage.com";
            }
            else
            {
                return (new StorageConfigurationState
                {
                    Provider = effectiveProvider,
                    IsR2Selected = true,
                    IsConfiguredAndValid = false,
                    ErrorReason = effectiveProvider == "Supabase" || effectiveProvider == "S3"
                        ? "Object storage endpoint must be configured."
                        : "Either R2 account ID or object storage endpoint must be configured."
                }, null);
            }

            string resolvedRegion;
            string? normalizedRegion = string.IsNullOrWhiteSpace(regionRaw) ? null : regionRaw.Trim().ToLowerInvariant();
            if (effectiveProvider == "Supabase" || effectiveProvider == "S3")
            {
                if (string.IsNullOrWhiteSpace(normalizedRegion) ||
                    string.Equals(normalizedRegion, "auto", StringComparison.OrdinalIgnoreCase) ||
                    !SafeRegionRegex.IsMatch(normalizedRegion))
                {
                    return (new StorageConfigurationState
                    {
                        Provider = effectiveProvider,
                        IsR2Selected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = $"A valid explicit signing region (e.g. eu-west-1) is required for {effectiveProvider} storage."
                    }, null);
                }

                resolvedRegion = normalizedRegion;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(normalizedRegion) || string.Equals(normalizedRegion, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    resolvedRegion = "auto";
                }
                else if (!SafeRegionRegex.IsMatch(normalizedRegion))
                {
                    return (new StorageConfigurationState
                    {
                        Provider = effectiveProvider,
                        IsR2Selected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Configured object storage region contains invalid characters."
                    }, null);
                }
                else
                {
                    resolvedRegion = normalizedRegion;
                }
            }

            return (new StorageConfigurationState
            {
                Provider = effectiveProvider,
                IsR2Selected = true,
                IsConfiguredAndValid = true
            }, new R2StorageOptions
            {
                Provider = effectiveProvider,
                AccountId = accountId ?? string.Empty,
                Region = resolvedRegion,
                BucketName = bucketName,
                AccessKeyId = accessKeyId,
                SecretAccessKey = secretAccessKey,
                Endpoint = resolvedEndpoint
            });
        }
    }

    public sealed class UnconfiguredFileStorageService : IFileStorageService
    {
        private readonly string _reason;

        public UnconfiguredFileStorageService(string? reason = null)
        {
            _reason = string.IsNullOrWhiteSpace(reason)
                ? "Cloud object storage is not configured."
                : reason;
        }

        public Task<string> UploadAsync(StorageCategory category, string storageToken, Stream content, string contentType, CancellationToken cancellationToken = default)
            => throw new StorageNotConfiguredException(_reason);

        public Task<StorageDownloadResult?> OpenReadAsync(StorageCategory category, string storageToken, CancellationToken cancellationToken = default)
            => throw new StorageNotConfiguredException(_reason);

        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageCategory category, string storageToken, CancellationToken cancellationToken = default)
            => throw new StorageNotConfiguredException(_reason);

        public Task<bool> ExistsAsync(StorageCategory category, string storageToken, CancellationToken cancellationToken = default)
            => throw new StorageNotConfiguredException(_reason);

        public Task DeleteAsync(StorageCategory category, string storageToken, CancellationToken cancellationToken = default)
            => throw new StorageNotConfiguredException(_reason);
    }

    public sealed class R2FileStorageService : IFileStorageService, IDisposable
    {
        private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);
        private readonly IAmazonS3 _s3Client;
        private readonly bool _ownsClient;
        private readonly string _bucketName;
        private readonly bool _disablePayloadSigning;
        private readonly ILogger<R2FileStorageService> _logger;
        private bool _disposed;

        public R2FileStorageService(R2StorageOptions options, ILogger<R2FileStorageService> logger)
            : this(CreateS3Client(options), ownsClient: true, options.BucketName, logger, IsHttpsEndpoint(options.Endpoint))
        {
        }

        public R2FileStorageService(
            IAmazonS3 s3Client,
            bool ownsClient,
            string bucketName,
            ILogger<R2FileStorageService> logger,
            bool? disablePayloadSigning = null)
        {
            _s3Client = s3Client ?? throw new ArgumentNullException(nameof(s3Client));
            _ownsClient = ownsClient;
            _bucketName = string.IsNullOrWhiteSpace(bucketName)
                ? throw new ArgumentException("Bucket name is required.", nameof(bucketName))
                : bucketName;
            _disablePayloadSigning = disablePayloadSigning ?? IsHttpsEndpoint(s3Client.Config?.ServiceURL);
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        private static bool IsHttpsEndpoint(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return true;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                   string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        }

        public static IAmazonS3 CreateS3Client(R2StorageOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            string authRegion = string.IsNullOrWhiteSpace(options.Region) ? "auto" : options.Region.Trim();

            var config = new AmazonS3Config
            {
                ServiceURL = options.Endpoint,
                ForcePathStyle = true,
                AuthenticationRegion = authRegion,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                Timeout = OperationTimeout,
                MaxErrorRetry = 2
            };

            var credentials = new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey);
            return new AmazonS3Client(credentials, config);
        }

        public async Task<string> UploadAsync(
            StorageCategory category,
            string storageToken,
            Stream content,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));

            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string objectKey = StorageTokenHelper.BuildR2ObjectKey(category, cleanToken);

            if (content.CanSeek)
            {
                content.Position = 0;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(OperationTimeout);

            var request = new PutObjectRequest
            {
                BucketName = _bucketName,
                Key = objectKey,
                InputStream = content,
                ContentType = string.IsNullOrWhiteSpace(contentType)
                    ? StorageTokenHelper.GetMimeType(category, cleanToken)
                    : contentType,
                AutoCloseStream = false,
                AutoResetStreamPosition = true,
                DisablePayloadSigning = _disablePayloadSigning,
                UseChunkEncoding = false
            };

            await _s3Client.PutObjectAsync(request, timeoutCts.Token);
            return cleanToken;
        }

        public async Task<StorageDownloadResult?> OpenReadAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string objectKey = StorageTokenHelper.BuildR2ObjectKey(category, cleanToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(OperationTimeout);

            GetObjectResponse? response = null;
            try
            {
                response = await _s3Client.GetObjectAsync(new GetObjectRequest
                {
                    BucketName = _bucketName,
                    Key = objectKey
                }, timeoutCts.Token);

                string contentType = !string.IsNullOrWhiteSpace(response.Headers?.ContentType)
                    ? response.Headers.ContentType
                    : StorageTokenHelper.GetMimeType(category, cleanToken);

                long? length = response.ContentLength >= 0 ? response.ContentLength : null;
                return new StorageDownloadResult(response.ResponseStream, contentType, length, ownerResource: response);
            }
            catch (AmazonS3Exception ex) when (IsNotFound(ex))
            {
                response?.Dispose();
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                response?.Dispose();
                _logger.LogWarning("Object storage retrieval failed ({Category}, Status={StatusCode}).", category, (ex as AmazonS3Exception)?.StatusCode);
                throw;
            }
            catch
            {
                response?.Dispose();
                throw;
            }
        }

        public async Task<StorageObjectMetadata?> GetMetadataAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string objectKey = StorageTokenHelper.BuildR2ObjectKey(category, cleanToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(OperationTimeout);

            try
            {
                var meta = await _s3Client.GetObjectMetadataAsync(new GetObjectMetadataRequest
                {
                    BucketName = _bucketName,
                    Key = objectKey
                }, timeoutCts.Token);

                string? etag = string.IsNullOrWhiteSpace(meta.ETag)
                    ? null
                    : meta.ETag.Trim().Trim('"');

                return new StorageObjectMetadata
                {
                    ContentLength = meta.ContentLength,
                    ContentType = meta.Headers?.ContentType,
                    ETag = etag
                };
            }
            catch (AmazonS3Exception ex) when (IsNotFound(ex))
            {
                return null;
            }
        }

        public async Task<bool> ExistsAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            return await GetMetadataAsync(category, storageToken, cancellationToken) != null;
        }

        public async Task DeleteAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string objectKey = StorageTokenHelper.BuildR2ObjectKey(category, cleanToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(OperationTimeout);

            try
            {
                await _s3Client.DeleteObjectAsync(new DeleteObjectRequest
                {
                    BucketName = _bucketName,
                    Key = objectKey
                }, timeoutCts.Token);
            }
            catch (AmazonS3Exception ex) when (IsNotFound(ex))
            {
                // Deletion is idempotent for missing objects
            }
        }

        private static bool IsNotFound(AmazonS3Exception ex)
        {
            return ex.StatusCode == HttpStatusCode.NotFound ||
                   string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ex.ErrorCode, "NotFound", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsClient)
            {
                _s3Client.Dispose();
            }
        }
    }
}
