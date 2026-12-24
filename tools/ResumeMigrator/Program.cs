using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using backend.Data;
using backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ResumeMigrator
{
    internal static class Program
    {
        private static string? GetEnvOnly(string _, string nestedEnvKey, string flatEnvKey)
        {
            var val = Environment.GetEnvironmentVariable(nestedEnvKey);
            if (!string.IsNullOrWhiteSpace(val)) return val.Trim();

            val = Environment.GetEnvironmentVariable(flatEnvKey);
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        public static async Task<int> Main(string[] args)
        {
            bool execute = false;
            bool dryRunExplicit = false;
            bool includeOrphans = false;
            bool allowDevHttpR2 = false;
            string? uploadsDir = null;
            string? reportPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--execute":
                        execute = true;
                        break;
                    case "--dry-run":
                        dryRunExplicit = true;
                        break;
                    case "--include-orphans":
                        includeOrphans = true;
                        break;
                    case "--allow-dev-http":
                    case "--allow-dev-http-r2":
                        allowDevHttpR2 = true;
                        break;
                    case "--uploads-dir":
                        if (i + 1 >= args.Length) { Console.Error.WriteLine("Missing value for --uploads-dir."); return 2; }
                        uploadsDir = args[++i];
                        break;
                    case "--report":
                        if (i + 1 >= args.Length) { Console.Error.WriteLine("Missing value for --report."); return 2; }
                        reportPath = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine($"Unknown argument: {args[i]}");
                        return 2;
                }
            }

            if (execute && dryRunExplicit)
            {
                Console.Error.WriteLine("Cannot specify both --dry-run and --execute.");
                return 2;
            }

            string resolvedUploadsDir = !string.IsNullOrWhiteSpace(uploadsDir)
                ? Path.GetFullPath(uploadsDir)
                : ResolveDefaultUploadsDir();

            // Resolve DB connection strictly from environment variables (never log connection string or credentials)
            string? rawDbCheck = GetEnvOnly("ConnectionStrings:DefaultConnection", "ConnectionStrings__DefaultConnection", "DATABASE_CONNECTION");
            if (string.IsNullOrWhiteSpace(rawDbCheck))
            {
                Console.Error.WriteLine("DATABASE_CONNECTION (or ConnectionStrings__DefaultConnection) environment variable is required.");
                return 2;
            }

            ResolvedDatabaseConfig resolvedDb;
            try
            {
                bool allowSqliteInTool = !execute || allowDevHttpR2;
                resolvedDb = DatabaseConfigurationResolver.Resolve(GetEnvOnly, isDevelopment: allowSqliteInTool);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Database configuration error: {ex.Message}");
                return 2;
            }

            var dbOptionsBuilder = new DbContextOptionsBuilder<RecruitmentDbContext>();
            if (resolvedDb.UseSqlite)
            {
                dbOptionsBuilder.UseSqlite(resolvedDb.ConnectionString);
            }
            else
            {
                dbOptionsBuilder.UseMySql(resolvedDb.ConnectionString, resolvedDb.MySqlVersion!, mysqlOptions =>
                {
                    mysqlOptions.CommandTimeout(resolvedDb.CommandTimeoutSeconds);
                });
            }

            // Resolve cloud S3-compatible object storage (Supabase S3 / Cloudflare R2) strictly from environment variables (no local fallback)
            var (storageState, r2Options) = R2ConfigurationResolver.Resolve(GetEnvOnly, isDevelopment: allowDevHttpR2);
            bool hasCloudStorage = storageState.IsCloudStorageSelected && storageState.IsConfiguredAndValid && r2Options != null;

            if (execute && !hasCloudStorage)
            {
                Console.Error.WriteLine($"Execution aborted: {storageState.ErrorReason ?? "Valid object storage configuration (Supabase S3 or R2) via environment variables is required for --execute."}");
                return 2;
            }

            using var loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning));
            using var r2Service = hasCloudStorage ? new R2FileStorageService(r2Options!, loggerFactory.CreateLogger<R2FileStorageService>()) : null;

            await using var db = new RecruitmentDbContext(dbOptionsBuilder.Options);
            var engine = new ResumeMigrationEngine(db, r2Service, hasCloudStorage);
            var report = await engine.RunAsync(new MigrationOptions
            {
                Execute = execute,
                IncludeOrphans = includeOrphans,
                UploadsDirectory = resolvedUploadsDir,
                ReportOutputPath = reportPath
            });

            var jsonOpts = new JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            };
            string reportJson = JsonSerializer.Serialize(report, jsonOpts);

            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(reportPath));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                await File.WriteAllTextAsync(reportPath, reportJson);
            }

            PrintAnonymizedSummary(report, storageState.Provider);
            return (report.FailedCount > 0 || report.ConflictMismatchCount > 0 || report.MigrationStopped) ? 1 : 0;
        }

        private static string ResolveDefaultUploadsDir()
        {
            string candidate = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "backend", "uploads"));
            if (Directory.Exists(candidate)) return candidate;
            return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "uploads"));
        }

        private static void PrintAnonymizedSummary(MigrationReport report, string storageProvider)
        {
            Console.WriteLine($"Mode                     : {report.Mode}");
            Console.WriteLine($"StorageProvider          : {storageProvider}");
            Console.WriteLine($"R2Configured             : {report.R2Configured}");
            Console.WriteLine($"IncludeOrphans           : {report.IncludeOrphans}");
            Console.WriteLine($"TotalProfileReferences   : {report.TotalProfileReferences}");
            Console.WriteLine($"TotalApplicationRefs     : {report.TotalApplicationReferences}");
            Console.WriteLine($"DistinctReferenced       : {report.DistinctReferencedCount}");
            Console.WriteLine($"AvailableLocally         : {report.AvailableReferencedCount}");
            Console.WriteLine($"MissingLocally           : {report.MissingReferencedCount}");
            Console.WriteLine($"InvalidTokens            : {report.InvalidTokenCount}");
            Console.WriteLine($"InvalidSignatures        : {report.InvalidSignatureCount}");
            Console.WriteLine($"OrphanFilesFound         : {report.OrphanFilesFound}");
            Console.WriteLine($"DryRunReady              : {report.DryRunReadyCount}");
            Console.WriteLine($"UploadedVerified         : {report.UploadedVerifiedCount}");
            Console.WriteLine($"SkippedExistingMatch     : {report.SkippedExistingMatchCount}");
            Console.WriteLine($"ConflictMismatchSkipped  : {report.ConflictMismatchCount}");
            Console.WriteLine($"FailedCount              : {report.FailedCount}");
            Console.WriteLine($"MigrationStopped         : {report.MigrationStopped}");
            if (!string.IsNullOrWhiteSpace(report.StoppedReason))
            {
                Console.WriteLine($"StoppedReason            : {report.StoppedReason}");
            }
        }
    }
}
