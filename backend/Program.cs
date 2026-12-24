using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using backend.Data;
using backend.Services;
using System.IO;
using Microsoft.OpenApi.Models;

static string? GetNonEmptyConfig(IConfiguration config, string sectionKey, string nestedEnvKey, string flatEnvKey)
{
    var val = Environment.GetEnvironmentVariable(nestedEnvKey);
    if (!string.IsNullOrWhiteSpace(val)) return val.Trim();

    val = config[flatEnvKey];
    if (!string.IsNullOrWhiteSpace(val)) return val.Trim();

    val = Environment.GetEnvironmentVariable(flatEnvKey);
    if (!string.IsNullOrWhiteSpace(val)) return val.Trim();

    val = config[sectionKey];
    return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
}

static (bool UseSqlite, string ConnectionString, MySqlServerVersion? MySqlVersion, int CommandTimeoutSeconds) ResolveDatabaseConfig(
    IConfiguration config,
    IHostEnvironment env)
{
    var resolved = DatabaseConfigurationResolver.Resolve(
        (sectionKey, nestedEnvKey, flatEnvKey) => GetNonEmptyConfig(config, sectionKey, nestedEnvKey, flatEnvKey),
        env.IsDevelopment());
    return (resolved.UseSqlite, resolved.ConnectionString, resolved.MySqlVersion, resolved.CommandTimeoutSeconds);
}

// Load local .env file if it exists
var envPath = Path.Combine(Directory.GetCurrentDirectory(), ".env");
if (File.Exists(envPath))
{
    foreach (var line in File.ReadAllLines(envPath))
    {
        var parts = line.Split('=', 2);
        if (parts.Length == 2)
        {
            Environment.SetEnvironmentVariable(parts[0].Trim(), parts[1].Trim());
        }
    }
}

var builder = WebApplication.CreateBuilder(args);

// Bind Render's dynamic PORT if supplied and no explicit --urls / ASPNETCORE_URLS override exists
var portEnv = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(portEnv) &&
    int.TryParse(portEnv, out int dynamicPort) &&
    dynamicPort > 0 &&
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) &&
    !args.Any(a => a.Equals("--urls", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--urls=", StringComparison.OrdinalIgnoreCase)))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{dynamicPort}");
}

// Configure forwarded headers safely (trusts loopback proxy by default + optional explicit proxy config, never blind wildcard trust)
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    int forwardLimit = int.TryParse(
        GetNonEmptyConfig(builder.Configuration, "ForwardedHeaders:ForwardLimit", "ForwardedHeaders__ForwardLimit", "FORWARDED_HEADERS_LIMIT"),
        out int parsedLimit) && parsedLimit > 0 ? parsedLimit : 1;
    options.ForwardLimit = forwardLimit;

    var knownProxies = GetNonEmptyConfig(builder.Configuration, "ForwardedHeaders:KnownProxies", "ForwardedHeaders__KnownProxies", "FORWARDED_KNOWN_PROXIES");
    if (!string.IsNullOrWhiteSpace(knownProxies))
    {
        foreach (var ipStr in knownProxies.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IPAddress.TryParse(ipStr.Trim(), out var ip))
            {
                options.KnownProxies.Add(ip);
            }
        }
    }

    var knownNetworks = GetNonEmptyConfig(builder.Configuration, "ForwardedHeaders:KnownNetworks", "ForwardedHeaders__KnownNetworks", "FORWARDED_KNOWN_NETWORKS");
    if (!string.IsNullOrWhiteSpace(knownNetworks))
    {
        foreach (var cidr in knownNetworks.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = cidr.Trim().Split('/', 2);
            if (parts.Length == 2 && IPAddress.TryParse(parts[0], out var prefix) && int.TryParse(parts[1], out int prefixLen))
            {
                options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, prefixLen));
            }
        }
    }

    // Opt-in only when running behind managed PaaS reverse proxies (e.g., Render internal proxy network)
    var trustPrivate = GetNonEmptyConfig(builder.Configuration, "ForwardedHeaders:TrustPrivateNetworks", "ForwardedHeaders__TrustPrivateNetworks", "TRUST_PRIVATE_PROXY_NETWORKS");
    if (string.Equals(trustPrivate, "true", StringComparison.OrdinalIgnoreCase))
    {
        options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
        options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("172.16.0.0"), 12));
        options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("192.168.0.0"), 16));
        options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("100.64.0.0"), 10));
    }
});

// Add services to the container.
builder.Services.AddControllers();

// Register Swagger Generator only in Development
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new OpenApiInfo { Title = "RecruitNexus API", Version = "v1" });
        c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
            Name = "Authorization",
            In = ParameterLocation.Header,
            Type = SecuritySchemeType.ApiKey,
            Scheme = "Bearer"
        });
        c.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                },
                new string[] {}
            }
        });
    });
}

// Setup CORS (localhost:5173 allowed only in Development; Production requires explicit origins)
var allowedOrigins = new List<string>();
if (builder.Environment.IsDevelopment())
{
    allowedOrigins.Add("http://localhost:5173");
}

var configOrigins = GetNonEmptyConfig(builder.Configuration, "Cors:AllowedOrigins", "Cors__AllowedOrigins", "CORS_ALLOWED_ORIGINS");

if (!string.IsNullOrWhiteSpace(configOrigins))
{
    var parsedOrigins = configOrigins.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                     .Select(o => o.Trim().TrimEnd('/'))
                                     .Where(o => !string.IsNullOrWhiteSpace(o));
    foreach (var origin in parsedOrigins)
    {
        if (origin.Contains('*'))
        {
            throw new InvalidOperationException("Wildcard CORS origins are not allowed.");
        }
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Invalid CORS origin configured: '{origin}'.");
        }
        if (!allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            allowedOrigins.Add(origin);
        }
    }
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp", policy =>
    {
        policy.WithOrigins(allowedOrigins.ToArray())
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

// Configure API Rate Limiting (configurable via RateLimiting:* section or RATE_LIMIT_* env vars)
int authPermitLimit = int.TryParse(
    GetNonEmptyConfig(builder.Configuration, "RateLimiting:AuthPermitLimit", "RateLimiting__AuthPermitLimit", "RATE_LIMIT_AUTH_PERMIT"),
    out int parsedAuthLimit) && parsedAuthLimit > 0 ? parsedAuthLimit : 15;
int authWindowSeconds = int.TryParse(
    GetNonEmptyConfig(builder.Configuration, "RateLimiting:AuthWindowSeconds", "RateLimiting__AuthWindowSeconds", "RATE_LIMIT_AUTH_WINDOW_SECONDS"),
    out int parsedAuthWindow) && parsedAuthWindow > 0 ? parsedAuthWindow : 60;
int aiPermitLimit = int.TryParse(
    GetNonEmptyConfig(builder.Configuration, "RateLimiting:AiPermitLimit", "RateLimiting__AiPermitLimit", "RATE_LIMIT_AI_PERMIT"),
    out int parsedAiLimit) && parsedAiLimit > 0 ? parsedAiLimit : 20;
int aiWindowSeconds = int.TryParse(
    GetNonEmptyConfig(builder.Configuration, "RateLimiting:AiWindowSeconds", "RateLimiting__AiWindowSeconds", "RATE_LIMIT_AI_WINDOW_SECONDS"),
    out int parsedAiWindow) && parsedAiWindow > 0 ? parsedAiWindow : 60;

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }
        else
        {
            context.HttpContext.Response.Headers.RetryAfter = "60";
        }
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new { message = "Too many requests. Please try again later." }, cancellationToken);
    };

    // Anonymous auth endpoints partitioned by trusted client IP (resolved by ForwardedHeaders middleware)
    options.AddPolicy("auth", httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"ip:{clientIp}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitLimit,
                Window = TimeSpan.FromSeconds(authWindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    // Authenticated AI endpoints partitioned by user ID
    options.AddPolicy("ai", httpContext =>
    {
        var userClaim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                        ?? httpContext.User.FindFirst("sub")?.Value
                        ?? httpContext.User.FindFirst("id")?.Value;
        var key = !string.IsNullOrWhiteSpace(userClaim)
            ? $"user:{userClaim}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: key,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = aiPermitLimit,
                Window = TimeSpan.FromSeconds(aiWindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

// Configure Database Connection (SQLite restricted strictly to Development; MySQL/TiDB required in Production)
var dbConfig = ResolveDatabaseConfig(builder.Configuration, builder.Environment);

builder.Services.AddDbContext<RecruitmentDbContext>(options =>
{
    if (!dbConfig.UseSqlite)
    {
        options.UseMySql(dbConfig.ConnectionString, dbConfig.MySqlVersion!, mysqlOptions =>
        {
            mysqlOptions.EnableRetryOnFailure(
                maxRetryCount: 3,
                maxRetryDelay: TimeSpan.FromSeconds(3),
                errorNumbersToAdd: null);
            mysqlOptions.CommandTimeout(dbConfig.CommandTimeoutSeconds);
        });
    }
    else
    {
        options.UseSqlite(dbConfig.ConnectionString);
    }
});

// Configure JWT Authentication
var jwtSecret = backend.Controllers.JwtHelper.GetJwtSecret(builder.Configuration, builder.Environment);
var key = Encoding.ASCII.GetBytes(jwtSecret);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ValidateIssuer = false,
        ValidateAudience = false,
        ClockSkew = TimeSpan.Zero
    };
});

builder.Services.AddAuthorization();

// Register services
builder.Services.AddHttpClient();
builder.Services.AddHttpClient(GmailAccessTokenProvider.GmailHttpClientName, client =>
{
    client.Timeout = GmailApiEmailService.DefaultSendTimeout;
});
builder.Services.AddScoped<IGeminiService, GeminiService>();

// Configure Email Delivery (Gmail API over HTTPS recommended for Production; MailKit SMTP preserved for local Development)
var emailResolution = EmailProviderResolver.Resolve(
    (sectionKey, nestedEnvKey, flatEnvKey) => GetNonEmptyConfig(builder.Configuration, sectionKey, nestedEnvKey, flatEnvKey),
    builder.Environment.IsDevelopment());

builder.Services.AddSingleton(emailResolution.GmailOptions);
builder.Services.AddSingleton<IGmailTokenProvider, GmailAccessTokenProvider>();
if (emailResolution.Provider == EmailProviderKind.Smtp)
{
    builder.Services.AddTransient<IEmailService, EmailService>();
}
else
{
    builder.Services.AddTransient<IEmailService, GmailApiEmailService>();
}
builder.Services.AddHostedService<InterviewReminderBackgroundService>();

// Configure Object Storage (Development defaults to Local unless cloud S3/Supabase/R2 is configured; Production requires valid cloud object storage)
var (storageState, r2Options) = R2ConfigurationResolver.Resolve(
    (sectionKey, nestedEnvKey, flatEnvKey) => GetNonEmptyConfig(builder.Configuration, sectionKey, nestedEnvKey, flatEnvKey),
    builder.Environment.IsDevelopment());

builder.Services.AddSingleton(storageState);
if (!storageState.IsConfiguredAndValid)
{
    builder.Services.AddSingleton<IFileStorageService>(_ => new UnconfiguredFileStorageService(storageState.ErrorReason));
}
else if (storageState.IsCloudStorageSelected && r2Options != null)
{
    builder.Services.AddSingleton(r2Options);
    builder.Services.AddSingleton<IFileStorageService>(sp =>
        new R2FileStorageService(
            sp.GetRequiredService<R2StorageOptions>(),
            sp.GetRequiredService<ILogger<R2FileStorageService>>()));
}
else
{
    builder.Services.AddSingleton<IFileStorageService>(_ => new LocalFileStorageService());
}
builder.Services.AddScoped<IResumeTextExtractor, ResumeTextExtractor>();

var app = builder.Build();

// Run Database Initialization / Migrations on Startup
bool dbInitialized = false;
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RecruitmentDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        if (dbConfig.UseSqlite)
        {
            // Keep EnsureCreated strictly for Development SQLite
            db.Database.EnsureCreated();
        }
        else if (app.Environment.IsDevelopment())
        {
            // Use EF Core Migrations automatically only in Development MySQL
            db.Database.Migrate();
        }

        DatabaseSeeder.Seed(db, app.Environment.IsDevelopment());
        dbInitialized = true;
    }
    catch (Exception ex)
    {
        dbInitialized = false;
        logger.LogCritical("Database initialization failed ({ErrorType}). Readiness checks will report unavailable until resolved.", ex.GetType().Name);
        if (app.Environment.IsDevelopment())
        {
            logger.LogError(ex, "Development database initialization error details.");
        }
    }
}

// Configure the HTTP request pipeline.

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment() && allowedOrigins.Count == 0)
{
    app.Logger.LogError("CORS_ALLOWED_ORIGINS (or Cors__AllowedOrigins) is not configured for Production. Cross-origin browser requests will be denied.");
}

if (!storageState.IsConfiguredAndValid)
{
    app.Logger.LogError("Object storage configuration is missing or invalid ({Reason}). Readiness checks will return 503 until resolved.", storageState.ErrorReason ?? "Unconfigured");
}

if (emailResolution.Provider == EmailProviderKind.GmailApi && !emailResolution.GmailOptions.IsConfiguredAndValid)
{
    app.Logger.LogWarning("Email delivery is set to Gmail API, but configuration is incomplete ({Reason}). Emails will be skipped without failing startup.", emailResolution.WarningReason ?? "Unconfigured");
}

app.UseExceptionHandler(exceptionHandlerApp =>
{
    exceptionHandlerApp.Run(async context =>
    {
        var exceptionHandlerPathFeature = context.Features.Get<IExceptionHandlerPathFeature>();
        if (exceptionHandlerPathFeature?.Error is StorageNotConfiguredException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new { message = "Object storage service is not configured." });
            return;
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";

        if (exceptionHandlerPathFeature?.Error != null)
        {
            var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
            if (app.Environment.IsDevelopment())
            {
                logger.LogError(exceptionHandlerPathFeature.Error, "Unhandled exception occurred while processing request path {Path}", exceptionHandlerPathFeature.Path);
            }
            else
            {
                logger.LogError("Unhandled exception ({ErrorType}) occurred while processing request path {Path}", exceptionHandlerPathFeature.Error.GetType().Name, exceptionHandlerPathFeature.Path);
            }
        }

        await context.Response.WriteAsJsonAsync(new { message = "An error occurred while processing your request." });
    });
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "RecruitNexus API v1");
        c.RoutePrefix = "swagger";
    });
}

app.UseCors("AllowReactApp");
app.UseHttpsRedirection();

app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" }))
   .AllowAnonymous();

app.MapGet("/api/health/ready", async (RecruitmentDbContext db, IConfiguration config, IHostEnvironment env) =>
{
    if (!env.IsDevelopment() && dbConfig.UseSqlite)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (!dbInitialized)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    bool dbReady = false;
    try
    {
        dbReady = await db.Database.CanConnectAsync();
    }
    catch
    {
        dbReady = false;
    }

    if (!storageState.IsConfiguredAndValid)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (!env.IsDevelopment())
    {
        if (!storageState.IsCloudStorageSelected)
        {
            return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var geminiKey = GetNonEmptyConfig(config, "Gemini:ApiKey", "Gemini__ApiKey", "GEMINI_API_KEY");
        bool corsReady = allowedOrigins.Count > 0;
        if (!dbReady || string.IsNullOrWhiteSpace(geminiKey) || !corsReady)
        {
            return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
    else if (!dbReady)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new { status = "ready" });
}).AllowAnonymous();

app.MapControllers();

app.Run();
