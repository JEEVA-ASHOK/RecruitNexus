using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using backend.Data;
using backend.Services;
using Microsoft.EntityFrameworkCore;

namespace ResumeMigrator
{
    public sealed class ResumeMigrationEngine
    {
        private static readonly Regex UserGuidPattern = new(@"^\d+_[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\.[A-Za-z0-9]+$", RegexOptions.Compiled);
        private static readonly Regex OpaqueGuidPattern = new(@"^(?:res_)?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\.[A-Za-z0-9]+$", RegexOptions.Compiled);

        private readonly RecruitmentDbContext _db;
        private readonly IFileStorageService? _r2Storage;
        private readonly bool _r2Configured;

        public ResumeMigrationEngine(RecruitmentDbContext db, IFileStorageService? r2Storage, bool r2Configured)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _r2Storage = r2Storage;
            _r2Configured = r2Configured;
        }

        public async Task<MigrationReport> RunAsync(MigrationOptions options, CancellationToken cancellationToken = default)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.UploadsDirectory))
                throw new ArgumentException("UploadsDirectory is required.", nameof(options));

            if (options.Execute && (!_r2Configured || _r2Storage == null))
            {
                throw new StorageNotConfiguredException("Cannot execute migration: valid Cloudflare R2 configuration is required. Local fallback is disabled.");
            }

            string uploadsRoot = Path.GetFullPath(options.UploadsDirectory);

            // 1. Read existing DB ResumePath references strictly read-only (never modify records)
            var profileRefs = await _db.Profiles
                .AsNoTracking()
                .Where(p => p.ResumePath != null && p.ResumePath.Trim() != string.Empty)
                .Select(p => p.ResumePath)
                .ToListAsync(cancellationToken);

            var applicationRefs = await _db.Applications
                .AsNoTracking()
                .Where(a => a.ResumePath != null && a.ResumePath.Trim() != string.Empty)
                .Select(a => a.ResumePath!)
                .ToListAsync(cancellationToken);

            var distinctMap = new Dictionary<string, (bool InProfiles, bool InApps)>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in profileRefs)
            {
                var key = raw.Trim();
                distinctMap[key] = distinctMap.TryGetValue(key, out var existing)
                    ? (true, existing.InApps)
                    : (true, false);
            }
            foreach (var raw in applicationRefs)
            {
                var key = raw.Trim();
                distinctMap[key] = distinctMap.TryGetValue(key, out var existing)
                    ? (existing.InProfiles, true)
                    : (false, true);
            }

            int availableCount = 0;
            int missingCount = 0;
            int invalidTokenCount = 0;
            int invalidSigCount = 0;
            int uploadedVerifiedCount = 0;
            int skippedMatchCount = 0;
            int conflictCount = 0;
            int failedCount = 0;
            int dryRunReadyCount = 0;
            bool migrationStopped = false;
            string? stoppedReason = null;

            var referencedItems = new List<AnonymizedMigrationItem>();
            var missingItems = new List<AnonymizedMigrationItem>();
            var referencedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 2. Process distinct referenced tokens
            foreach (var kvp in distinctMap.OrderBy(k => AnonymizeToken(k.Key), StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string rawToken = kvp.Key;
                bool inProfiles = kvp.Value.InProfiles;
                bool inApps = kvp.Value.InApps;

                string refId = AnonymizeToken(rawToken);
                string ext = Path.GetExtension(rawToken).ToLowerInvariant();
                string pattern = ClassifyTokenPattern(rawToken);

                string cleanToken;
                try
                {
                    cleanToken = StorageTokenHelper.ValidateToken(StorageCategory.Resume, rawToken);
                }
                catch (InvalidStorageTokenException ex)
                {
                    invalidTokenCount++;
                    referencedItems.Add(new AnonymizedMigrationItem
                    {
                        ReferenceId = refId,
                        Extension = ext,
                        TokenPattern = pattern,
                        ReferencedByProfile = inProfiles,
                        ReferencedByApplication = inApps,
                        Outcome = MigrationItemOutcome.InvalidToken,
                        FailureReason = ex.Message
                    });
                    continue;
                }

                referencedFileNames.Add(cleanToken);

                string fullLocalPath = Path.GetFullPath(Path.Combine(uploadsRoot, cleanToken));
                if (!fullLocalPath.StartsWith(uploadsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(fullLocalPath))
                {
                    missingCount++;
                    var missingItem = new AnonymizedMigrationItem
                    {
                        ReferenceId = refId,
                        Extension = ext,
                        TokenPattern = pattern,
                        ReferencedByProfile = inProfiles,
                        ReferencedByApplication = inApps,
                        Outcome = MigrationItemOutcome.MissingLocal
                    };
                    referencedItems.Add(missingItem);
                    missingItems.Add(missingItem);
                    continue;
                }

                var processed = await ProcessLocalFileAsync(
                    cleanToken,
                    fullLocalPath,
                    refId,
                    ext,
                    pattern,
                    inProfiles,
                    inApps,
                    isOrphan: false,
                    options,
                    cancellationToken);

                availableCount++;
                referencedItems.Add(processed);

                switch (processed.Outcome)
                {
                    case MigrationItemOutcome.DryRunReady: dryRunReadyCount++; break;
                    case MigrationItemOutcome.UploadedVerified: uploadedVerifiedCount++; break;
                    case MigrationItemOutcome.SkippedExistingMatch: skippedMatchCount++; break;
                    case MigrationItemOutcome.ConflictMismatchSkipped: conflictCount++; break;
                    case MigrationItemOutcome.InvalidSignature: invalidSigCount++; break;
                    case MigrationItemOutcome.UploadFailed:
                        failedCount++;
                        migrationStopped = true;
                        stoppedReason = processed.FailureReason ?? "Migration stopped due to upload, metadata, or verification failure.";
                        break;
                }

                if (migrationStopped)
                {
                    break;
                }
            }

            // 3. Identify orphan local files (do not upload unless IncludeOrphans == true; never delete)
            var orphanItems = new List<AnonymizedMigrationItem>();
            if (!migrationStopped && Directory.Exists(uploadsRoot))
            {
                var diskFiles = Directory.GetFiles(uploadsRoot, "*", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => AnonymizeToken(Path.GetFileName(f)), StringComparer.Ordinal);

                foreach (var diskFilePath in diskFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string fileName = Path.GetFileName(diskFilePath);
                    if (referencedFileNames.Contains(fileName))
                    {
                        continue;
                    }

                    string refId = AnonymizeToken(fileName);
                    string ext = Path.GetExtension(fileName).ToLowerInvariant();
                    string pattern = ClassifyTokenPattern(fileName);

                    string cleanOrphanToken;
                    try
                    {
                        cleanOrphanToken = StorageTokenHelper.ValidateToken(StorageCategory.Resume, fileName);
                    }
                    catch (InvalidStorageTokenException ex)
                    {
                        orphanItems.Add(new AnonymizedMigrationItem
                        {
                            ReferenceId = refId,
                            Extension = ext,
                            TokenPattern = pattern,
                            IsOrphan = true,
                            Outcome = MigrationItemOutcome.InvalidToken,
                            FailureReason = ex.Message
                        });
                        continue;
                    }

                    if (!options.IncludeOrphans)
                    {
                        var info = new FileInfo(diskFilePath);
                        orphanItems.Add(new AnonymizedMigrationItem
                        {
                            ReferenceId = refId,
                            Extension = ext,
                            TokenPattern = pattern,
                            IsOrphan = true,
                            SizeBytes = info.Length,
                            Outcome = MigrationItemOutcome.OrphanSkipped
                        });
                        continue;
                    }

                    var orphanProcessed = await ProcessLocalFileAsync(
                        cleanOrphanToken,
                        diskFilePath,
                        refId,
                        ext,
                        pattern,
                        inProfiles: false,
                        inApps: false,
                        isOrphan: true,
                        options,
                        cancellationToken);

                    orphanItems.Add(orphanProcessed);
                    switch (orphanProcessed.Outcome)
                    {
                        case MigrationItemOutcome.DryRunReady: dryRunReadyCount++; break;
                        case MigrationItemOutcome.UploadedVerified: uploadedVerifiedCount++; break;
                        case MigrationItemOutcome.SkippedExistingMatch: skippedMatchCount++; break;
                        case MigrationItemOutcome.ConflictMismatchSkipped: conflictCount++; break;
                        case MigrationItemOutcome.InvalidSignature: invalidSigCount++; break;
                        case MigrationItemOutcome.UploadFailed:
                            failedCount++;
                            migrationStopped = true;
                            stoppedReason = orphanProcessed.FailureReason ?? "Migration stopped due to upload, metadata, or verification failure.";
                            break;
                    }

                    if (migrationStopped)
                    {
                        break;
                    }
                }
            }

            var report = new MigrationReport
            {
                GeneratedAtUtc = DateTime.UtcNow,
                Mode = options.Execute ? "execute" : "dry-run",
                R2Configured = _r2Configured,
                IncludeOrphans = options.IncludeOrphans,
                TotalProfileReferences = profileRefs.Count,
                TotalApplicationReferences = applicationRefs.Count,
                DistinctReferencedCount = distinctMap.Count,
                AvailableReferencedCount = availableCount,
                MissingReferencedCount = missingCount,
                InvalidTokenCount = invalidTokenCount,
                InvalidSignatureCount = invalidSigCount,
                OrphanFilesFound = orphanItems.Count,
                UploadedVerifiedCount = uploadedVerifiedCount,
                SkippedExistingMatchCount = skippedMatchCount,
                ConflictMismatchCount = conflictCount,
                FailedCount = failedCount,
                DryRunReadyCount = dryRunReadyCount,
                MigrationStopped = migrationStopped,
                StoppedReason = stoppedReason
            };

            report.ReferencedItems.AddRange(referencedItems);
            report.MissingItems.AddRange(missingItems);
            report.OrphanItems.AddRange(orphanItems);
            return report;
        }

        private async Task<AnonymizedMigrationItem> ProcessLocalFileAsync(
            string cleanToken,
            string fullLocalPath,
            string refId,
            string ext,
            string pattern,
            bool inProfiles,
            bool inApps,
            bool isOrphan,
            MigrationOptions options,
            CancellationToken cancellationToken)
        {
            byte[] fileBytes = await File.ReadAllBytesAsync(fullLocalPath, cancellationToken);
            if (fileBytes.Length == 0 || fileBytes.Length > ResumeTextExtractor.MaxResumeBytes || !HasValidResumeFileContent(fileBytes, ext))
            {
                return new AnonymizedMigrationItem
                {
                    ReferenceId = refId,
                    Extension = ext,
                    TokenPattern = pattern,
                    ReferencedByProfile = inProfiles,
                    ReferencedByApplication = inApps,
                    IsOrphan = isOrphan,
                    SizeBytes = fileBytes.Length,
                    Outcome = MigrationItemOutcome.InvalidSignature,
                    FailureReason = "File failed size or signature validation."
                };
            }

            string sha256Hex = ComputeSha256Hex(fileBytes);
            string shaPrefix = sha256Hex[..12];

            // Inspect remote metadata if R2 destination is configured
            if (_r2Configured && _r2Storage != null)
            {
                StorageObjectMetadata? existingMeta;
                try
                {
                    existingMeta = await _r2Storage.GetMetadataAsync(StorageCategory.Resume, cleanToken, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return new AnonymizedMigrationItem
                    {
                        ReferenceId = refId,
                        Extension = ext,
                        TokenPattern = pattern,
                        ReferencedByProfile = inProfiles,
                        ReferencedByApplication = inApps,
                        IsOrphan = isOrphan,
                        SizeBytes = fileBytes.Length,
                        Sha256Prefix = shaPrefix,
                        Outcome = MigrationItemOutcome.UploadFailed,
                        FailureReason = $"HeadObject check failed ({ex.GetType().Name})."
                    };
                }

                if (existingMeta != null)
                {
                    bool matches;
                    try
                    {
                        matches = await VerifyRemoteObjectBySha256Async(cleanToken, existingMeta, fileBytes.Length, sha256Hex, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return new AnonymizedMigrationItem
                        {
                            ReferenceId = refId,
                            Extension = ext,
                            TokenPattern = pattern,
                            ReferencedByProfile = inProfiles,
                            ReferencedByApplication = inApps,
                            IsOrphan = isOrphan,
                            SizeBytes = fileBytes.Length,
                            Sha256Prefix = shaPrefix,
                            Outcome = MigrationItemOutcome.UploadFailed,
                            FailureReason = $"Existing remote object SHA256 verification failed ({ex.GetType().Name})."
                        };
                    }

                    if (matches)
                    {
                        return new AnonymizedMigrationItem
                        {
                            ReferenceId = refId,
                            Extension = ext,
                            TokenPattern = pattern,
                            ReferencedByProfile = inProfiles,
                            ReferencedByApplication = inApps,
                            IsOrphan = isOrphan,
                            SizeBytes = fileBytes.Length,
                            Sha256Prefix = shaPrefix,
                            Outcome = MigrationItemOutcome.SkippedExistingMatch,
                            LengthVerified = true,
                            IntegrityVerified = true
                        };
                    }

                    // Never overwrite an existing mismatching object
                    return new AnonymizedMigrationItem
                    {
                        ReferenceId = refId,
                        Extension = ext,
                        TokenPattern = pattern,
                        ReferencedByProfile = inProfiles,
                        ReferencedByApplication = inApps,
                        IsOrphan = isOrphan,
                        SizeBytes = fileBytes.Length,
                        Sha256Prefix = shaPrefix,
                        Outcome = MigrationItemOutcome.ConflictMismatchSkipped,
                        FailureReason = "Remote object already exists with differing length or SHA256 digest; overwrite blocked."
                    };
                }
            }

            if (!options.Execute)
            {
                return new AnonymizedMigrationItem
                {
                    ReferenceId = refId,
                    Extension = ext,
                    TokenPattern = pattern,
                    ReferencedByProfile = inProfiles,
                    ReferencedByApplication = inApps,
                    IsOrphan = isOrphan,
                    SizeBytes = fileBytes.Length,
                    Sha256Prefix = shaPrefix,
                    Outcome = MigrationItemOutcome.DryRunReady
                };
            }

            // Execute single upload attempt (no retries after upload may have succeeded) + mandatory download SHA256 verification
            string contentType = StorageTokenHelper.GetMimeType(StorageCategory.Resume, cleanToken);
            try
            {
                await using var uploadStream = new MemoryStream(fileBytes, writable: false);
                await _r2Storage!.UploadAsync(StorageCategory.Resume, cleanToken, uploadStream, contentType, cancellationToken);

                var postMeta = await _r2Storage.GetMetadataAsync(StorageCategory.Resume, cleanToken, cancellationToken);
                if (postMeta == null)
                {
                    throw new IOException("Post-upload HeadObject returned not found.");
                }

                bool verified = await VerifyRemoteObjectByDownloadAsync(cleanToken, postMeta, fileBytes.Length, sha256Hex, cancellationToken);
                if (!verified)
                {
                    throw new IOException("Post-upload downloaded content length or SHA256 verification failed.");
                }

                return new AnonymizedMigrationItem
                {
                    ReferenceId = refId,
                    Extension = ext,
                    TokenPattern = pattern,
                    ReferencedByProfile = inProfiles,
                    ReferencedByApplication = inApps,
                    IsOrphan = isOrphan,
                    SizeBytes = fileBytes.Length,
                    Sha256Prefix = shaPrefix,
                    Outcome = MigrationItemOutcome.UploadedVerified,
                    LengthVerified = true,
                    IntegrityVerified = true
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new AnonymizedMigrationItem
                {
                    ReferenceId = refId,
                    Extension = ext,
                    TokenPattern = pattern,
                    ReferencedByProfile = inProfiles,
                    ReferencedByApplication = inApps,
                    IsOrphan = isOrphan,
                    SizeBytes = fileBytes.Length,
                    Sha256Prefix = shaPrefix,
                    Outcome = MigrationItemOutcome.UploadFailed,
                    FailureReason = $"Upload or post-upload verification failed without retry ({ex.GetType().Name})."
                };
            }
        }

        private async Task<bool> VerifyRemoteObjectBySha256Async(
            string cleanToken,
            StorageObjectMetadata meta,
            long expectedLength,
            string expectedSha256Hex,
            CancellationToken cancellationToken)
        {
            if (meta.ContentLength != expectedLength)
            {
                return false;
            }

            return await VerifyRemoteObjectByDownloadAsync(cleanToken, meta, expectedLength, expectedSha256Hex, cancellationToken);
        }

        private async Task<bool> VerifyRemoteObjectByDownloadAsync(
            string cleanToken,
            StorageObjectMetadata meta,
            long expectedLength,
            string expectedSha256Hex,
            CancellationToken cancellationToken)
        {
            if (meta.ContentLength != expectedLength || _r2Storage == null)
            {
                return false;
            }

            await using var download = await _r2Storage.OpenReadAsync(StorageCategory.Resume, cleanToken, cancellationToken);
            if (download == null)
            {
                return false;
            }

            if (download.ContentLength.HasValue && download.ContentLength.Value != expectedLength)
            {
                return false;
            }

            using var sha = SHA256.Create();
            byte[] buffer = new byte[81920];
            long totalBytesRead = 0;
            int bytesRead;
            while ((bytesRead = await download.Content.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                sha.TransformBlock(buffer, 0, bytesRead, null, 0);
                totalBytesRead += bytesRead;
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            if (totalBytesRead != expectedLength || sha.Hash == null)
            {
                return false;
            }

            string remoteShaHex = Convert.ToHexString(sha.Hash).ToLowerInvariant();
            return string.Equals(remoteShaHex, expectedSha256Hex, StringComparison.OrdinalIgnoreCase);
        }

        public static bool HasValidResumeFileContent(byte[] bytes, string extension)
        {
            switch (extension.ToLowerInvariant())
            {
                case ".pdf":
                    return bytes.Length >= 5 &&
                           bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46 && bytes[4] == 0x2D;
                case ".docx":
                    if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B || bytes[2] != 0x03 || bytes[3] != 0x04)
                        return false;
                    try
                    {
                        using var ms = new MemoryStream(bytes, writable: false);
                        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
                        return archive.GetEntry("word/document.xml") != null;
                    }
                    catch
                    {
                        return false;
                    }
                case ".txt":
                    foreach (byte b in bytes)
                    {
                        if (b == 0x00 || (b < 0x20 && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n'))
                            return false;
                    }
                    try
                    {
                        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                        _ = strictUtf8.GetString(bytes);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                default:
                    return false;
            }
        }

        public static string AnonymizeToken(string rawToken)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken ?? string.Empty));
            return "ref_" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
        }

        private static string ClassifyTokenPattern(string rawToken)
        {
            if (UserGuidPattern.IsMatch(rawToken)) return "UserGuid";
            if (OpaqueGuidPattern.IsMatch(rawToken)) return "OpaqueGuid";
            return "LegacyName";
        }

        private static string ComputeSha256Hex(byte[] bytes)
            => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
