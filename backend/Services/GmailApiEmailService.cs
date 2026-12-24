using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace backend.Services
{
    public enum EmailProviderKind
    {
        GmailApi,
        Smtp
    }

    public sealed class GmailEmailOptions
    {
        public string ClientId { get; init; } = string.Empty;
        public string ClientSecret { get; init; } = string.Empty;
        public string RefreshToken { get; init; } = string.Empty;
        public string SenderEmail { get; init; } = string.Empty;
        public string SenderName { get; init; } = "RecruitNexus Portal";
        public bool ExplicitlySelected { get; init; }
        public bool IsConfiguredAndValid { get; init; }
        public string? ErrorReason { get; init; }
    }

    public sealed class EmailProviderResolution
    {
        public EmailProviderKind Provider { get; init; }
        public bool ExplicitlySelected { get; init; }
        public GmailEmailOptions GmailOptions { get; init; } = new();
        public string? WarningReason { get; init; }
    }

    public static class EmailProviderResolver
    {
        public static EmailProviderResolution Resolve(
            Func<string, string, string, string?> getConfig,
            bool isDevelopment)
        {
            if (getConfig == null) throw new ArgumentNullException(nameof(getConfig));

            string? providerRaw = TrimOrNull(getConfig("Email:Provider", "Email__Provider", "EMAIL_PROVIDER"));
            string? clientId = TrimOrNull(getConfig("Gmail:ClientId", "Gmail__ClientId", "GMAIL_CLIENT_ID"));
            string? clientSecret = TrimOrNull(getConfig("Gmail:ClientSecret", "Gmail__ClientSecret", "GMAIL_CLIENT_SECRET"));
            string? refreshToken = TrimOrNull(getConfig("Gmail:RefreshToken", "Gmail__RefreshToken", "GMAIL_REFRESH_TOKEN"));
            string? senderEmail = TrimOrNull(getConfig("Gmail:SenderEmail", "Gmail__SenderEmail", "GMAIL_SENDER_EMAIL"));
            string senderName = TrimOrNull(getConfig("Gmail:SenderName", "Gmail__SenderName", "GMAIL_SENDER_NAME"))
                                ?? "RecruitNexus Portal";

            bool anyGmailFieldPresent = !string.IsNullOrWhiteSpace(clientId) ||
                                        !string.IsNullOrWhiteSpace(clientSecret) ||
                                        !string.IsNullOrWhiteSpace(refreshToken) ||
                                        !string.IsNullOrWhiteSpace(senderEmail);

            bool wantsGmailApi = string.Equals(providerRaw, "GmailApi", StringComparison.OrdinalIgnoreCase);
            bool wantsSmtp = string.Equals(providerRaw, "Smtp", StringComparison.OrdinalIgnoreCase);

            // Validate Gmail fields without throwing so missing credentials never crash startup
            var missingFields = new List<string>(4);
            if (string.IsNullOrWhiteSpace(clientId)) missingFields.Add("GMAIL_CLIENT_ID");
            if (string.IsNullOrWhiteSpace(clientSecret)) missingFields.Add("GMAIL_CLIENT_SECRET");
            if (string.IsNullOrWhiteSpace(refreshToken)) missingFields.Add("GMAIL_REFRESH_TOKEN");
            if (string.IsNullOrWhiteSpace(senderEmail)) missingFields.Add("GMAIL_SENDER_EMAIL");

            bool senderEmailValid = !string.IsNullOrWhiteSpace(senderEmail) &&
                                    !ContainsControlOrLineBreak(senderEmail) &&
                                    MailboxAddress.TryParse(senderEmail, out var parsedSender) &&
                                    !string.IsNullOrWhiteSpace(parsedSender.Address) &&
                                    parsedSender.Address.Contains('@');

            string? gmailError = null;
            if (missingFields.Count > 0)
            {
                gmailError = $"Gmail API configuration is incomplete (missing: {string.Join(", ", missingFields)}).";
            }
            else if (!senderEmailValid)
            {
                gmailError = "Configured GMAIL_SENDER_EMAIL is invalid.";
            }

            if (!string.IsNullOrWhiteSpace(providerRaw) && !wantsGmailApi && !wantsSmtp)
            {
                // Unsupported explicit provider must never silently fall back to SMTP
                return new EmailProviderResolution
                {
                    Provider = EmailProviderKind.GmailApi,
                    ExplicitlySelected = true,
                    WarningReason = "Unsupported EMAIL_PROVIDER specified; email delivery is disabled until corrected.",
                    GmailOptions = new GmailEmailOptions
                    {
                        ExplicitlySelected = true,
                        IsConfiguredAndValid = false,
                        ErrorReason = "Unsupported EMAIL_PROVIDER specified."
                    }
                };
            }

            if (wantsSmtp)
            {
                return new EmailProviderResolution
                {
                    Provider = EmailProviderKind.Smtp,
                    ExplicitlySelected = true,
                    GmailOptions = new GmailEmailOptions
                    {
                        ExplicitlySelected = false,
                        IsConfiguredAndValid = false,
                        ErrorReason = "SMTP provider explicitly selected."
                    }
                };
            }

            EmailProviderKind selectedProvider;
            bool explicitSelection = wantsGmailApi;

            if (wantsGmailApi || anyGmailFieldPresent || !isDevelopment)
            {
                selectedProvider = EmailProviderKind.GmailApi;
            }
            else
            {
                // Local Development preserves existing MailKit SMTP fallback when Gmail API is not configured
                selectedProvider = EmailProviderKind.Smtp;
            }

            bool gmailValid = selectedProvider == EmailProviderKind.GmailApi && gmailError == null;

            return new EmailProviderResolution
            {
                Provider = selectedProvider,
                ExplicitlySelected = explicitSelection,
                WarningReason = selectedProvider == EmailProviderKind.GmailApi ? gmailError : null,
                GmailOptions = new GmailEmailOptions
                {
                    ClientId = clientId ?? string.Empty,
                    ClientSecret = clientSecret ?? string.Empty,
                    RefreshToken = refreshToken ?? string.Empty,
                    SenderEmail = senderEmail ?? string.Empty,
                    SenderName = senderName,
                    ExplicitlySelected = explicitSelection,
                    IsConfiguredAndValid = gmailValid,
                    ErrorReason = gmailError
                }
            };
        }

        private static string? TrimOrNull(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static bool ContainsControlOrLineBreak(string value)
        {
            foreach (char ch in value)
            {
                if (ch == '\r' || ch == '\n' || ch == '\0')
                {
                    return true;
                }
            }
            return false;
        }
    }

    public interface IGmailTokenProvider
    {
        Task<string?> GetAccessTokenAsync(
            bool forceRefresh = false,
            string? failedToken = null,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Thread-safe singleton OAuth2 access token refresher and in-memory cache for Gmail API calls.
    /// Keeps credentials and tokens strictly in memory with no disk or database persistence.
    /// </summary>
    public sealed class GmailAccessTokenProvider : IGmailTokenProvider, IDisposable
    {
        public const string OAuthTokenEndpoint = "https://oauth2.googleapis.com/token";
        public const string GmailHttpClientName = "GmailApi";
        internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);
        internal static readonly TimeSpan RefreshBeforeExpiryBuffer = TimeSpan.FromSeconds(60);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly GmailEmailOptions _options;
        private readonly ILogger<GmailAccessTokenProvider> _logger;
        private readonly TimeProvider _timeProvider;
        private readonly TimeSpan _requestTimeout;
        private readonly SemaphoreSlim _refreshLock = new(1, 1);

        private string? _cachedAccessToken;
        private DateTimeOffset _expiresAtUtc = DateTimeOffset.MinValue;
        private bool _disposed;

        [ActivatorUtilitiesConstructor]
        public GmailAccessTokenProvider(
            IHttpClientFactory httpClientFactory,
            GmailEmailOptions options,
            ILogger<GmailAccessTokenProvider> logger)
            : this(httpClientFactory, options, logger, TimeProvider.System, DefaultRequestTimeout)
        {
        }

        public GmailAccessTokenProvider(
            IHttpClientFactory httpClientFactory,
            GmailEmailOptions options,
            ILogger<GmailAccessTokenProvider> logger,
            TimeProvider timeProvider,
            TimeSpan? requestTimeout = null)
        {
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _timeProvider = timeProvider ?? TimeProvider.System;
            _requestTimeout = requestTimeout.HasValue && requestTimeout.Value > TimeSpan.Zero
                ? requestTimeout.Value
                : DefaultRequestTimeout;
        }

        public async Task<string?> GetAccessTokenAsync(
            bool forceRefresh = false,
            string? failedToken = null,
            CancellationToken cancellationToken = default)
        {
            if (_disposed || !_options.IsConfiguredAndValid)
            {
                return null;
            }

            await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DateTimeOffset now = _timeProvider.GetUtcNow();

                if (IsCachedTokenValidUnsafe(now))
                {
                    if (!forceRefresh)
                    {
                        return _cachedAccessToken;
                    }

                    // If another concurrent caller already rotated away from failedToken, reuse the fresh token.
                    if (!string.IsNullOrEmpty(failedToken) &&
                        !string.Equals(_cachedAccessToken, failedToken, StringComparison.Ordinal))
                    {
                        return _cachedAccessToken;
                    }
                }

                // Clear stale or invalidated cached token before requesting a new one
                _cachedAccessToken = null;
                _expiresAtUtc = DateTimeOffset.MinValue;

                return await RefreshTokenUnsafeAsync(now, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private bool IsCachedTokenValidUnsafe(DateTimeOffset nowUtc)
        {
            return !string.IsNullOrWhiteSpace(_cachedAccessToken) &&
                   nowUtc + RefreshBeforeExpiryBuffer < _expiresAtUtc;
        }

        private async Task<string?> RefreshTokenUnsafeAsync(DateTimeOffset requestStartedUtc, CancellationToken cancellationToken)
        {
            if (!GmailEmailRedactor.IsHttpsUri(OAuthTokenEndpoint))
            {
                _logger.LogError("OAuth token endpoint must use HTTPS.");
                return null;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_requestTimeout);

            try
            {
                HttpClient httpClient = _httpClientFactory.CreateClient(GmailHttpClientName);

                using var request = new HttpRequestMessage(HttpMethod.Post, OAuthTokenEndpoint)
                {
                    Content = new FormUrlEncodedContent(new[]
                    {
                        new KeyValuePair<string, string>("client_id", _options.ClientId),
                        new KeyValuePair<string, string>("client_secret", _options.ClientSecret),
                        new KeyValuePair<string, string>("refresh_token", _options.RefreshToken),
                        new KeyValuePair<string, string>("grant_type", "refresh_token")
                    })
                };

                using HttpResponseMessage response = await httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                string responseBody = await ReadBoundedResponseAsync(response.Content, timeoutCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    string safeError = ExtractSafeOAuthErrorCode(responseBody);
                    _logger.LogError(
                        "Gmail OAuth token refresh failed with HTTP {StatusCode} ({OAuthError}).",
                        (int)response.StatusCode,
                        safeError);
                    return null;
                }

                if (!TryParseTokenResponse(responseBody, out string accessToken, out long expiresInSeconds))
                {
                    _logger.LogError("Gmail OAuth token response was missing required fields or had invalid format.");
                    return null;
                }

                DateTimeOffset nowAfterResponse = _timeProvider.GetUtcNow();
                DateTimeOffset effectiveNow = nowAfterResponse >= requestStartedUtc ? nowAfterResponse : requestStartedUtc;

                _cachedAccessToken = accessToken;
                _expiresAtUtc = effectiveNow.AddSeconds(expiresInSeconds);
                return _cachedAccessToken;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError("Gmail OAuth token refresh timed out after {TimeoutSeconds}s.", _requestTimeout.TotalSeconds);
                return null;
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(
                    "Gmail OAuth token refresh failed due to network error ({ErrorType}): {Message}",
                    ex.GetType().Name,
                    GmailEmailRedactor.RedactSecrets(ex.Message, _options.ClientSecret, _options.RefreshToken, _options.ClientId));
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(
                    "Gmail OAuth token refresh encountered an unexpected error ({ErrorType}): {Message}",
                    ex.GetType().Name,
                    GmailEmailRedactor.RedactSecrets(ex.Message, _options.ClientSecret, _options.RefreshToken, _options.ClientId));
                return null;
            }
        }

        internal static bool TryParseTokenResponse(string json, out string accessToken, out long expiresInSeconds)
        {
            accessToken = string.Empty;
            expiresInSeconds = 0;

            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                if (!doc.RootElement.TryGetProperty("access_token", out JsonElement tokenEl) ||
                    tokenEl.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                string? rawToken = tokenEl.GetString();
                if (string.IsNullOrWhiteSpace(rawToken))
                {
                    return false;
                }

                if (doc.RootElement.TryGetProperty("token_type", out JsonElement typeEl))
                {
                    if (typeEl.ValueKind != JsonValueKind.String ||
                        !string.Equals(typeEl.GetString()?.Trim(), "Bearer", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                if (!doc.RootElement.TryGetProperty("expires_in", out JsonElement expEl) ||
                    expEl.ValueKind != JsonValueKind.Number ||
                    !expEl.TryGetInt64(out long parsedExpiresIn) ||
                    parsedExpiresIn <= 0)
                {
                    return false;
                }

                accessToken = rawToken.Trim();
                // Cap maximum cached lifetime defensively at 24 hours
                expiresInSeconds = Math.Min(parsedExpiresIn, 86400L);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string ExtractSafeOAuthErrorCode(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "empty_response";
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out JsonElement errEl) &&
                    errEl.ValueKind == JsonValueKind.String)
                {
                    string? code = errEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(code) && code.Length <= 64 && Regex.IsMatch(code, @"^[A-Za-z0-9_.\-]+$"))
                    {
                        return code;
                    }
                }
            }
            catch (JsonException)
            {
                return "non_json_error";
            }

            return "unspecified_oauth_error";
        }

        internal static async Task<string> ReadBoundedResponseAsync(HttpContent content, CancellationToken cancellationToken)
        {
            if (content == null) return string.Empty;
            const int maxBytes = 64 * 1024;
            using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[4096];
            int totalRead = 0;
            while (totalRead < maxBytes)
            {
                int toRead = Math.Min(buffer.Length, maxBytes - totalRead);
                int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                ms.Write(buffer, 0, read);
                totalRead += read;
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cachedAccessToken = null;
            _refreshLock.Dispose();
        }
    }

    /// <summary>
    /// Sends platform HTML emails through the Gmail REST API over HTTPS using OAuth2 refresh tokens.
    /// Preserves the non-throwing IEmailService contract so email failures never crash HTTP requests or background jobs.
    /// </summary>
    public sealed class GmailApiEmailService : IEmailService
    {
        public const string GmailSendEndpoint = "https://gmail.googleapis.com/gmail/v1/users/me/messages/send";
        internal static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(15);

        private readonly GmailEmailOptions _options;
        private readonly IGmailTokenProvider _tokenProvider;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<GmailApiEmailService> _logger;
        private readonly TimeSpan _sendTimeout;

        [ActivatorUtilitiesConstructor]
        public GmailApiEmailService(
            GmailEmailOptions options,
            IGmailTokenProvider tokenProvider,
            IHttpClientFactory httpClientFactory,
            ILogger<GmailApiEmailService> logger)
            : this(options, tokenProvider, httpClientFactory, logger, DefaultSendTimeout)
        {
        }

        public GmailApiEmailService(
            GmailEmailOptions options,
            IGmailTokenProvider tokenProvider,
            IHttpClientFactory httpClientFactory,
            ILogger<GmailApiEmailService> logger,
            TimeSpan? sendTimeout = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _sendTimeout = sendTimeout.HasValue && sendTimeout.Value > TimeSpan.Zero
                ? sendTimeout.Value
                : DefaultSendTimeout;
        }

        public async Task SendEmailAsync(string toEmail, string subject, string htmlMessage)
        {
            if (!_options.IsConfiguredAndValid)
            {
                _logger.LogWarning(
                    "Gmail API email delivery skipped: {Reason}",
                    _options.ErrorReason ?? "Gmail API configuration is incomplete.");
                return;
            }

            if (string.IsNullOrWhiteSpace(toEmail) ||
                toEmail.Contains('\r') ||
                toEmail.Contains('\n') ||
                toEmail.Contains('\0') ||
                !MailboxAddress.TryParse(toEmail.Trim(), out var recipientAddress))
            {
                _logger.LogWarning("Gmail API email delivery skipped due to invalid recipient address.");
                return;
            }

            if (!MailboxAddress.TryParse(_options.SenderEmail, out var senderMailbox))
            {
                _logger.LogWarning("Gmail API email delivery skipped due to invalid sender configuration.");
                return;
            }

            if (!GmailEmailRedactor.IsHttpsUri(GmailSendEndpoint))
            {
                _logger.LogError("Gmail API endpoint must use HTTPS.");
                return;
            }

            string? currentAccessToken = null;
            string? refreshedAccessToken = null;

            try
            {
                string rawBase64Url = await BuildBase64UrlMimeMessageAsync(
                    new MailboxAddress(_options.SenderName, senderMailbox.Address),
                    recipientAddress,
                    subject,
                    htmlMessage).ConfigureAwait(false);

                string payloadJson = JsonSerializer.Serialize(new { raw = rawBase64Url });

                currentAccessToken = await _tokenProvider
                    .GetAccessTokenAsync(forceRefresh: false, failedToken: null, CancellationToken.None)
                    .ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(currentAccessToken))
                {
                    _logger.LogError("Gmail API email delivery aborted because no OAuth2 access token could be obtained.");
                    return;
                }

                HttpClient httpClient = _httpClientFactory.CreateClient(GmailAccessTokenProvider.GmailHttpClientName);

                var firstResult = await SendMessagePostAsync(httpClient, currentAccessToken, payloadJson, CancellationToken.None)
                    .ConfigureAwait(false);

                if (firstResult.IsSuccess)
                {
                    _logger.LogInformation("Email dispatched successfully via Gmail API.");
                    return;
                }

                if (firstResult.StatusCode == HttpStatusCode.Unauthorized)
                {
                    refreshedAccessToken = await _tokenProvider
                        .GetAccessTokenAsync(forceRefresh: true, failedToken: currentAccessToken, CancellationToken.None)
                        .ConfigureAwait(false);

                    if (string.IsNullOrWhiteSpace(refreshedAccessToken))
                    {
                        _logger.LogError("Gmail API returned HTTP 401 and OAuth2 token refresh failed.");
                        return;
                    }

                    // Retry at most once with the newly refreshed access token
                    var retryResult = await SendMessagePostAsync(httpClient, refreshedAccessToken, payloadJson, CancellationToken.None)
                        .ConfigureAwait(false);

                    if (retryResult.IsSuccess)
                    {
                        _logger.LogInformation("Email dispatched successfully via Gmail API after OAuth2 token refresh.");
                        return;
                    }

                    _logger.LogError(
                        "Gmail API email delivery failed after one 401 retry with HTTP {StatusCode} ({ApiError}).",
                        (int?)retryResult.StatusCode ?? 0,
                        retryResult.SafeErrorSummary);
                    return;
                }

                if (firstResult.TimedOut)
                {
                    _logger.LogError("Gmail API email delivery timed out after {TimeoutSeconds}s.", _sendTimeout.TotalSeconds);
                    return;
                }

                _logger.LogError(
                    "Gmail API email delivery failed with HTTP {StatusCode} ({ApiError}).",
                    (int?)firstResult.StatusCode ?? 0,
                    firstResult.SafeErrorSummary);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Gmail API email delivery encountered an unexpected error ({ErrorType}): {Message}",
                    ex.GetType().Name,
                    GmailEmailRedactor.RedactSecrets(
                        ex.Message,
                        _options.ClientSecret,
                        _options.RefreshToken,
                        _options.ClientId,
                        currentAccessToken,
                        refreshedAccessToken));
            }
        }

        private async Task<GmailSendAttemptResult> SendMessagePostAsync(
            HttpClient httpClient,
            string accessToken,
            string payloadJson,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_sendTimeout);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, GmailSendEndpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                using HttpResponseMessage response = await httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    return new GmailSendAttemptResult(true, response.StatusCode, false, "ok");
                }

                string body = await GmailAccessTokenProvider
                    .ReadBoundedResponseAsync(response.Content, timeoutCts.Token)
                    .ConfigureAwait(false);
                string safeSummary = ExtractSafeApiError(body);

                return new GmailSendAttemptResult(false, response.StatusCode, false, safeSummary);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new GmailSendAttemptResult(false, null, true, "timeout");
            }
            catch (HttpRequestException ex)
            {
                return new GmailSendAttemptResult(
                    false,
                    null,
                    false,
                    $"network_error:{GmailEmailRedactor.RedactSecrets(ex.Message, _options.ClientSecret, _options.RefreshToken, accessToken)}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new GmailSendAttemptResult(
                    false,
                    null,
                    false,
                    $"unexpected_error:{ex.GetType().Name}");
            }
        }

        internal static async Task<string> BuildBase64UrlMimeMessageAsync(
            MailboxAddress sender,
            MailboxAddress recipient,
            string subject,
            string htmlMessage)
        {
            string safeSubject = (subject ?? string.Empty).Replace("\r", " ").Replace("\n", " ");

            var message = new MimeMessage();
            message.From.Add(sender);
            message.To.Add(recipient);
            message.Subject = safeSubject;
            message.Body = new BodyBuilder
            {
                HtmlBody = htmlMessage ?? string.Empty
            }.ToMessageBody();

            using var ms = new MemoryStream();
            await message.WriteToAsync(ms).ConfigureAwait(false);
            return ToBase64Url(ms.ToArray());
        }

        internal static string ToBase64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
        }

        private static string ExtractSafeApiError(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "empty_response";
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out JsonElement errObj) &&
                    errObj.ValueKind == JsonValueKind.Object)
                {
                    string status = errObj.TryGetProperty("status", out var statusEl) && statusEl.ValueKind == JsonValueKind.String
                        ? statusEl.GetString() ?? "unknown"
                        : "unknown";
                    string code = errObj.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number
                        ? codeEl.GetRawText()
                        : "0";
                    return $"status={status},code={code}";
                }
            }
            catch (JsonException)
            {
                return "non_json_error";
            }
            return "api_error";
        }

        private sealed record GmailSendAttemptResult(
            bool IsSuccess,
            HttpStatusCode? StatusCode,
            bool TimedOut,
            string SafeErrorSummary);
    }

    public static class GmailEmailRedactor
    {
        private static readonly Regex BearerTokenRegex = new(
            @"Bearer\s+[A-Za-z0-9\-._~+/]+=*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex JsonSecretFieldRegex = new(
            "\"(access_token|refresh_token|client_secret)\"\\s*:\\s*\"[^\"]*\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex QueryTokenRegex = new(
            @"([?&](?:token|access_token|refresh_token|client_secret)=)[^&\s]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsHttpsUri(string? uriString)
        {
            return Uri.TryCreate(uriString, UriKind.Absolute, out var uri) &&
                   string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        }

        public static string RedactSecrets(string? input, params string?[] secrets)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            string sanitized = input;
            if (secrets != null)
            {
                foreach (string? secret in secrets)
                {
                    if (!string.IsNullOrWhiteSpace(secret))
                    {
                        sanitized = sanitized.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
                    }
                }
            }

            sanitized = BearerTokenRegex.Replace(sanitized, "Bearer [REDACTED]");
            sanitized = JsonSecretFieldRegex.Replace(sanitized, "\"$1\":\"[REDACTED]\"");
            sanitized = QueryTokenRegex.Replace(sanitized, "$1[REDACTED]");
            return sanitized;
        }
    }
}
