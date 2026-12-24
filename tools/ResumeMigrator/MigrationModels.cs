using System;
using System.Collections.Generic;

namespace ResumeMigrator
{
    public sealed class MigrationOptions
    {
        public bool Execute { get; init; }
        public bool IncludeOrphans { get; init; }
        public string UploadsDirectory { get; init; } = string.Empty;
        public string? ReportOutputPath { get; init; }
        public int MaxRetries { get; init; } = 3;
    }

    public enum MigrationItemOutcome
    {
        DryRunReady,
        UploadedVerified,
        SkippedExistingMatch,
        ConflictMismatchSkipped,
        MissingLocal,
        InvalidToken,
        InvalidSignature,
        UploadFailed,
        OrphanSkipped
    }

    public sealed class AnonymizedMigrationItem
    {
        public string ReferenceId { get; init; } = string.Empty;
        public string Extension { get; init; } = string.Empty;
        public string TokenPattern { get; init; } = string.Empty;
        public bool ReferencedByProfile { get; init; }
        public bool ReferencedByApplication { get; init; }
        public bool IsOrphan { get; init; }
        public long? SizeBytes { get; init; }
        public string? Sha256Prefix { get; init; }
        public MigrationItemOutcome Outcome { get; init; }
        public bool LengthVerified { get; init; }
        public bool IntegrityVerified { get; init; }
        public string? FailureReason { get; init; }
    }

    public sealed class MigrationReport
    {
        public DateTime GeneratedAtUtc { get; init; } = DateTime.UtcNow;
        public string Mode { get; init; } = "dry-run";
        public bool R2Configured { get; init; }
        public bool IncludeOrphans { get; init; }

        public int TotalProfileReferences { get; init; }
        public int TotalApplicationReferences { get; init; }
        public int DistinctReferencedCount { get; init; }
        public int AvailableReferencedCount { get; init; }
        public int MissingReferencedCount { get; init; }
        public int InvalidTokenCount { get; init; }
        public int InvalidSignatureCount { get; init; }
        public int OrphanFilesFound { get; init; }

        public int UploadedVerifiedCount { get; init; }
        public int SkippedExistingMatchCount { get; init; }
        public int ConflictMismatchCount { get; init; }
        public int FailedCount { get; init; }
        public int DryRunReadyCount { get; init; }
        public bool MigrationStopped { get; init; }
        public string? StoppedReason { get; init; }

        public List<AnonymizedMigrationItem> ReferencedItems { get; } = new();
        public List<AnonymizedMigrationItem> MissingItems { get; } = new();
        public List<AnonymizedMigrationItem> OrphanItems { get; } = new();
    }
}
