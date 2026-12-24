using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace backend.Data
{
    public sealed class ResolvedDatabaseConfig
    {
        public bool UseSqlite { get; init; }
        public string ConnectionString { get; init; } = string.Empty;
        public MySqlServerVersion? MySqlVersion { get; init; }
        public int CommandTimeoutSeconds { get; init; } = 30;
    }

    public static class DatabaseConfigurationResolver
    {
        private static readonly Regex TrustServerCertRegex = new(
            @"(?:^|;)\s*Trust\s*Server\s*Certificate\s*=\s*([^;]*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static ResolvedDatabaseConfig Resolve(
            Func<string, string, string, string?> getConfig,
            bool isDevelopment,
            string? sqliteBaseDirectory = null)
        {
            if (getConfig == null) throw new ArgumentNullException(nameof(getConfig));

            var rawConn = getConfig("ConnectionStrings:DefaultConnection", "ConnectionStrings__DefaultConnection", "DATABASE_CONNECTION");

            if (string.IsNullOrWhiteSpace(rawConn) ||
                rawConn.Equals("local-sqlite", StringComparison.OrdinalIgnoreCase))
            {
                if (!isDevelopment)
                {
                    throw new InvalidOperationException("Production database configuration is missing or set to SQLite. An explicit MySQL/TiDB connection string is required.");
                }

                string baseDir = string.IsNullOrWhiteSpace(sqliteBaseDirectory)
                    ? Directory.GetCurrentDirectory()
                    : sqliteBaseDirectory;
                var sqlitePath = Path.Combine(baseDir, "recruitment.db");
                return new ResolvedDatabaseConfig
                {
                    UseSqlite = true,
                    ConnectionString = $"Data Source={sqlitePath}",
                    MySqlVersion = null,
                    CommandTimeoutSeconds = 30
                };
            }

            if (rawConn.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
            {
                if (!isDevelopment)
                {
                    throw new InvalidOperationException("SQLite connection strings are not permitted in non-Development environments.");
                }

                return new ResolvedDatabaseConfig
                {
                    UseSqlite = true,
                    ConnectionString = rawConn,
                    MySqlVersion = null,
                    CommandTimeoutSeconds = 30
                };
            }

            // Never allow TrustServerCertificate in Production (even before MySqlConnectionStringBuilder parsing)
            if (!isDevelopment)
            {
                var trustMatch = TrustServerCertRegex.Match(rawConn);
                if (trustMatch.Success)
                {
                    throw new InvalidOperationException("TrustServerCertificate is not permitted in Production database connections. Explicit certificate verification (SslMode=VerifyFull) is required.");
                }
            }

            MySqlConnectionStringBuilder csb;
            try
            {
                csb = new MySqlConnectionStringBuilder(rawConn);
            }
            catch
            {
                throw new InvalidOperationException("Database connection string format is invalid.");
            }

            if (string.IsNullOrWhiteSpace(csb.Server) ||
                string.IsNullOrWhiteSpace(csb.UserID) ||
                string.IsNullOrWhiteSpace(csb.Database))
            {
                throw new InvalidOperationException("Database connection string must specify Server, UserID, and Database.");
            }

            var sslCa = getConfig("Database:SslCa", "Database__SslCa", "DATABASE_SSL_CA");
            if (!string.IsNullOrWhiteSpace(sslCa))
            {
                if (sslCa.Contains('\0'))
                {
                    throw new InvalidOperationException("Configured database SSL CA path is invalid.");
                }
                csb.SslCa = sslCa;
            }

            bool isLocalHost = csb.Server.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                               csb.Server.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                               csb.Server.Equals("::1", StringComparison.OrdinalIgnoreCase);

            if (!isDevelopment)
            {
                if (csb.SslMode == MySqlSslMode.None || csb.SslMode == MySqlSslMode.Disabled)
                {
                    throw new InvalidOperationException("SslMode=None or Disabled is not permitted in Production database connections. TLS encryption is required.");
                }

                if (!isLocalHost)
                {
                    // Production remote MySQL/TiDB connections must always enforce full CA + hostname verification
                    csb.SslMode = MySqlSslMode.VerifyFull;
                }
            }

            if (!rawConn.Contains("Connection Timeout", StringComparison.OrdinalIgnoreCase) &&
                !rawConn.Contains("ConnectionTimeout", StringComparison.OrdinalIgnoreCase))
            {
                csb.ConnectionTimeout = 10;
            }

            int cmdTimeout = int.TryParse(
                getConfig("Database:CommandTimeoutSeconds", "Database__CommandTimeoutSeconds", "DB_COMMAND_TIMEOUT_SECONDS"),
                out int parsedCmdTimeout) && parsedCmdTimeout > 0 ? parsedCmdTimeout : 30;

            var versionStr = getConfig("Database:ServerVersion", "Database__ServerVersion", "MYSQL_SERVER_VERSION");
            Version parsedVer = new Version(8, 0, 11); // TiDB-compatible default
            if (!string.IsNullOrWhiteSpace(versionStr) && Version.TryParse(versionStr, out var customVer))
            {
                parsedVer = customVer;
            }

            return new ResolvedDatabaseConfig
            {
                UseSqlite = false,
                ConnectionString = csb.ConnectionString,
                MySqlVersion = new MySqlServerVersion(parsedVer),
                CommandTimeoutSeconds = cmdTimeout
            };
        }
    }
}
