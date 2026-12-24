using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace backend.Services
{
    public enum StorageCategory
    {
        Resume,
        ProfilePhoto
    }

    public sealed class StorageDownloadResult : IAsyncDisposable, IDisposable
    {
        private readonly IDisposable? _ownerResource;
        private bool _disposed;

        public Stream Content { get; }
        public string ContentType { get; }
        public long? ContentLength { get; }

        public StorageDownloadResult(Stream content, string contentType, long? contentLength = null, IDisposable? ownerResource = null)
        {
            Content = content ?? throw new ArgumentNullException(nameof(content));
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
            ContentLength = contentLength;
            _ownerResource = ownerResource;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Content.Dispose();
            _ownerResource?.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await Content.DisposeAsync();
            if (_ownerResource is IAsyncDisposable asyncOwner)
            {
                await asyncOwner.DisposeAsync();
            }
            else
            {
                _ownerResource?.Dispose();
            }
        }
    }

    public sealed class StorageObjectMetadata
    {
        public long ContentLength { get; init; }
        public string? ContentType { get; init; }
        public string? ETag { get; init; }
    }

    public sealed class InvalidStorageTokenException : ArgumentException
    {
        public InvalidStorageTokenException(string message) : base(message) { }
    }

    public sealed class StorageNotConfiguredException : InvalidOperationException
    {
        public StorageNotConfiguredException(string message) : base(message) { }
    }

    public interface IFileStorageService
    {
        Task<string> UploadAsync(
            StorageCategory category,
            string storageToken,
            Stream content,
            string contentType,
            CancellationToken cancellationToken = default);

        Task<StorageDownloadResult?> OpenReadAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default);

        Task<StorageObjectMetadata?> GetMetadataAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default);

        Task<bool> ExistsAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default);

        Task DeleteAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default);
    }

    public static class StorageTokenHelper
    {
        private static readonly HashSet<string> AllowedResumeExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".docx", ".txt"
        };

        private static readonly HashSet<string> AllowedPhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp"
        };

        public static string ValidateToken(StorageCategory category, string? rawToken)
        {
            if (string.IsNullOrWhiteSpace(rawToken))
            {
                throw new InvalidStorageTokenException("Storage token is required.");
            }

            if (!string.Equals(rawToken, rawToken.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidStorageTokenException("Invalid storage token.");
            }

            if (rawToken.Length > 255)
            {
                throw new InvalidStorageTokenException("Storage token exceeds maximum allowed length.");
            }

            if (rawToken.Contains('\0') ||
                rawToken.Contains('/') ||
                rawToken.Contains('\\') ||
                rawToken.Contains("..", StringComparison.Ordinal) ||
                rawToken.Contains(':') ||
                rawToken.Contains('?') ||
                rawToken.Contains('#') ||
                rawToken.Contains('%'))
            {
                throw new InvalidStorageTokenException("Invalid storage token.");
            }

            var fileNameOnly = Path.GetFileName(rawToken);
            if (!string.Equals(fileNameOnly, rawToken, StringComparison.Ordinal))
            {
                throw new InvalidStorageTokenException("Invalid storage token.");
            }

            if (rawToken.StartsWith('.') || rawToken.EndsWith('.'))
            {
                throw new InvalidStorageTokenException("Invalid storage token.");
            }

            foreach (char ch in rawToken)
            {
                bool allowed = (ch >= 'a' && ch <= 'z') ||
                               (ch >= 'A' && ch <= 'Z') ||
                               (ch >= '0' && ch <= '9') ||
                               ch == '.' ||
                               ch == '-' ||
                               ch == '_';
                if (!allowed)
                {
                    throw new InvalidStorageTokenException("Invalid storage token.");
                }
            }

            string ext = Path.GetExtension(rawToken);
            var allowedExts = category == StorageCategory.Resume ? AllowedResumeExtensions : AllowedPhotoExtensions;
            if (string.IsNullOrEmpty(ext) || !allowedExts.Contains(ext))
            {
                throw new InvalidStorageTokenException("Unsupported file extension in storage token.");
            }

            return rawToken;
        }

        public static string BuildR2ObjectKey(StorageCategory category, string? rawToken)
        {
            string cleanToken = ValidateToken(category, rawToken);
            return category switch
            {
                StorageCategory.Resume => $"resumes/{cleanToken}",
                StorageCategory.ProfilePhoto => $"profile-photos/{cleanToken}",
                _ => throw new ArgumentOutOfRangeException(nameof(category))
            };
        }

        public static string GetMimeType(StorageCategory category, string? rawToken)
        {
            string cleanToken = ValidateToken(category, rawToken);
            string ext = Path.GetExtension(cleanToken).ToLowerInvariant();
            return ext switch
            {
                ".pdf" => "application/pdf",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".txt" => "text/plain",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "application/octet-stream"
            };
        }

        public static string GenerateOpaqueToken(StorageCategory category, string extension)
        {
            string prefix = category == StorageCategory.Resume ? "res" : "photo";
            string normalizedExt = (extension ?? string.Empty).Trim().ToLowerInvariant();
            string candidate = $"{prefix}_{Guid.NewGuid():D}{normalizedExt}";
            return ValidateToken(category, candidate);
        }
    }
}
