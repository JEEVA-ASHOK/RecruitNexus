using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace backend.Services
{
    public interface IEmailService
    {
        Task SendEmailAsync(string toEmail, string subject, string htmlMessage);
    }

    public class EmailService : IEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<EmailService> _logger;

        public EmailService(IConfiguration configuration, ILogger<EmailService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public async Task SendEmailAsync(string toEmail, string subject, string htmlMessage)
        {
            // Read configuration properties (Smtp__* env vars > SMTP_* flat env vars > IConfiguration/UserSecrets/appsettings)
            var server = GetConfigValue("Smtp:Server", "Smtp__Server", "SMTP_SERVER");
            var portStr = GetConfigValue("Smtp:Port", "Smtp__Port", "SMTP_PORT");
            var senderName = GetConfigValue("Smtp:SenderName", "Smtp__SenderName", "SMTP_SENDER_NAME") ?? "RecruitNexus Portal";
            var senderEmail = GetConfigValue("Smtp:SenderEmail", "Smtp__SenderEmail", "SMTP_SENDER_EMAIL");
            var password = GetConfigValue("Smtp:Password", "Smtp__Password", "SMTP_PASSWORD");
            var enableSslStr = GetConfigValue("Smtp:EnableSsl", "Smtp__EnableSsl", "SMTP_ENABLE_SSL");

            // Check if configurations are missing or set to placeholder
            if (string.IsNullOrWhiteSpace(server) || 
                string.IsNullOrWhiteSpace(senderEmail) || 
                string.IsNullOrWhiteSpace(password) ||
                senderEmail.Equals("YOUR_ACTUAL_GMAIL@gmail.com", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("SMTP configuration is incomplete or using placeholder values (Server, SenderEmail, or Password). Skipping email delivery.");
                return;
            }

            if (!int.TryParse(portStr, out int port))
            {
                port = 587; // default SMTP port
            }

            // Default EnableSsl to true when omitted so STARTTLS is not inadvertently disabled on port 587
            bool enableSsl = true;
            if (!string.IsNullOrWhiteSpace(enableSslStr) && bool.TryParse(enableSslStr, out bool parsedSsl))
            {
                enableSsl = parsedSsl;
            }

            try
            {
                var message = new MimeMessage();
                message.From.Add(new MailboxAddress(senderName, senderEmail));
                message.To.Add(new MailboxAddress("", toEmail));
                message.Subject = subject;

                var bodyBuilder = new BodyBuilder
                {
                    HtmlBody = htmlMessage
                };
                message.Body = bodyBuilder.ToMessageBody();

                using (var client = new SmtpClient())
                {
                    var secureSocketOption = SecureSocketOptions.StartTls;
                    if (port == 465)
                    {
                        secureSocketOption = SecureSocketOptions.SslOnConnect;
                    }
                    else if (!enableSsl)
                    {
                        secureSocketOption = SecureSocketOptions.None;
                    }

                    await client.ConnectAsync(server, port, secureSocketOption);
                    await client.AuthenticateAsync(senderEmail, password);
                    await client.SendAsync(message);
                    await client.DisconnectAsync(true);
                }

                _logger.LogInformation("Email dispatched successfully via SMTP.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to deliver email via MailKit SMTP. Continuing execution without throwing error.");
            }
        }

        private string? GetConfigValue(string sectionKey, string nestedEnvKey, string flatEnvKey)
        {
            var val = Environment.GetEnvironmentVariable(nestedEnvKey);
            if (!string.IsNullOrWhiteSpace(val)) return val;

            val = _configuration[flatEnvKey];
            if (!string.IsNullOrWhiteSpace(val)) return val;

            val = Environment.GetEnvironmentVariable(flatEnvKey);
            if (!string.IsNullOrWhiteSpace(val)) return val;

            val = _configuration[sectionKey];
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }
    }
}
