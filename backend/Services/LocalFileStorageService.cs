using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace backend.Services
{
    public sealed class LocalFileStorageService : IFileStorageService
    {
        private readonly string _uploadsRoot;

        public LocalFileStorageService(string? uploadsRoot = null)
        {
            _uploadsRoot = Path.GetFullPath(
                string.IsNullOrWhiteSpace(uploadsRoot)
                    ? Path.Combine(Directory.GetCurrentDirectory(), "uploads")
                    : uploadsRoot);
        }

        private string ResolveContainmentPath(StorageCategory category, string storageToken)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string baseDir = category switch
            {
                StorageCategory.Resume => _uploadsRoot,
                StorageCategory.ProfilePhoto => Path.GetFullPath(Path.Combine(_uploadsRoot, "profile-photos")),
                _ => throw new ArgumentOutOfRangeException(nameof(category))
            };

            string resolvedPath = Path.GetFullPath(Path.Combine(baseDir, cleanToken));
            if (!resolvedPath.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidStorageTokenException("Invalid destination storage path.");
            }

            return resolvedPath;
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
            string fullPath = ResolveContainmentPath(category, cleanToken);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (content.CanSeek)
            {
                content.Position = 0;
            }

            await using var fs = new FileStream(
                fullPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);

            await content.CopyToAsync(fs, cancellationToken);
            await fs.FlushAsync(cancellationToken);
            return cleanToken;
        }

        public Task<StorageDownloadResult?> OpenReadAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string fullPath = ResolveContainmentPath(category, cleanToken);
            if (!File.Exists(fullPath))
            {
                return Task.FromResult<StorageDownloadResult?>(null);
            }

            var fileInfo = new FileInfo(fullPath);
            var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                useAsync: true);

            string mimeType = StorageTokenHelper.GetMimeType(category, cleanToken);
            return Task.FromResult<StorageDownloadResult?>(
                new StorageDownloadResult(stream, mimeType, fileInfo.Length));
        }

        public Task<StorageObjectMetadata?> GetMetadataAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string cleanToken = StorageTokenHelper.ValidateToken(category, storageToken);
            string fullPath = ResolveContainmentPath(category, cleanToken);
            if (!File.Exists(fullPath))
            {
                return Task.FromResult<StorageObjectMetadata?>(null);
            }

            var fileInfo = new FileInfo(fullPath);
            return Task.FromResult<StorageObjectMetadata?>(new StorageObjectMetadata
            {
                ContentLength = fileInfo.Length,
                ContentType = StorageTokenHelper.GetMimeType(category, cleanToken),
                ETag = null
            });
        }

        public Task<bool> ExistsAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string fullPath = ResolveContainmentPath(category, storageToken);
            return Task.FromResult(File.Exists(fullPath));
        }

        public Task DeleteAsync(
            StorageCategory category,
            string storageToken,
            CancellationToken cancellationToken = default)
        {
            string fullPath = ResolveContainmentPath(category, storageToken);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
            return Task.CompletedTask;
        }
    }
}
