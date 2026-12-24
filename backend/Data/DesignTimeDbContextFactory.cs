using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace backend.Data
{
    /// <summary>
    /// Provides an offline design-time DbContext factory targeting MySQL/TiDB (8.0.11 compatibility)
    /// so EF Core migrations are always generated cleanly without requiring a live database connection.
    /// </summary>
    public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<RecruitmentDbContext>
    {
        public RecruitmentDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<RecruitmentDbContext>();
            var versionStr = Environment.GetEnvironmentVariable("MYSQL_SERVER_VERSION");
            var version = Version.TryParse(versionStr, out var parsed) ? parsed : new Version(8, 0, 11);
            var serverVersion = new MySqlServerVersion(version);

            // Placeholder string used strictly for offline schema model generation (never opened at design time)
            optionsBuilder.UseMySql(
                "Server=localhost;Port=3306;Database=recruitnexus_design;Uid=design_only;Pwd=design_only;",
                serverVersion);

            return new RecruitmentDbContext(optionsBuilder.Options);
        }
    }
}
