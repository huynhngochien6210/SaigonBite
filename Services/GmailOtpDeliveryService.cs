
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SaigonBite.Services
{
    public class GmailOtpDeliveryService : IOtpDeliveryService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<GmailOtpDeliveryService> _logger;

        public GmailOtpDeliveryService(
            IConfiguration configuration,
            ILogger<GmailOtpDeliveryService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public bool IsAvailable =>
            !string.IsNullOrWhiteSpace(_configuration["Smtp:Host"]) &&
            !string.IsNullOrWhiteSpace(_configuration["Smtp:Username"]) &&
            !string.IsNullOrWhiteSpace(_configuration["Smtp:Password"]) &&
            !string.IsNullOrWhiteSpace(_configuration["Smtp:SenderEmail"]) &&
            int.TryParse(_configuration["Smtp:Port"], out int port) &&
            port > 0 && port <= 65535;

        public async Task SendAsync(
            int userId,
            string destination,
            string purpose,
            string code,
            CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
            {
                throw new InvalidOperationException(
                    "SMTP configuration is incomplete.");
            }

            if (!MailboxAddress.TryParse(destination, out var recipient))
            {
                throw new InvalidOperationException(
                    "A valid email address is required for OTP delivery.");
            }

            string host = _configuration["Smtp:Host"]!;
            int port = int.Parse(_configuration["Smtp:Port"]!);

            string username = _configuration["Smtp:Username"]!;
            string password = _configuration["Smtp:Password"]!;

            string senderEmail = _configuration["Smtp:SenderEmail"]!;
            string senderName =
                _configuration["Smtp:SenderName"] ?? "SaigonBite";

            string subject = purpose switch
            {
                "Registration" =>
                    "SaigonBite - Account Verification",

                "PasswordReset" =>
                    "SaigonBite - Password Reset",

                "Reactivation" =>
                    "SaigonBite - Account Reactivation",

                _ =>
                    "SaigonBite - Verification Code"
            };

            var message = new MimeMessage();

            message.From.Add(
                new MailboxAddress(senderName, senderEmail));

            message.To.Add(recipient);

            message.Subject = subject;

            message.Body = new TextPart("plain")
            {
                Text = $"""
                    Hello,

                    Your SaigonBite verification code is:

                    {code}

                    This code will expire in 5 minutes.

                    Please do not share this code with anyone.

                    If you did not request this verification,
                    you can safely ignore this email.

                    Best regards,
                    SaigonBite Team
                    """
            };

            using var client = new SmtpClient();

            client.Timeout = 15000;

            try
            {
                await client.ConnectAsync(
                    host,
                    port,
                    SecureSocketOptions.StartTls,
                    cancellationToken);

                await client.AuthenticateAsync(
                    username,
                    password,
                    cancellationToken);

                await client.SendAsync(
                    message,
                    cancellationToken: cancellationToken);

                _logger.LogInformation(
                    "OTP email sent for UserId {UserId}, Purpose {Purpose}",
                    userId,
                    purpose);

                await client.DisconnectAsync(
                    true,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "OTP email delivery error for UserId {UserId}. Error type: {ErrorType}",
                    userId,
                    ex.GetType().Name);

                throw;
            }
        }
    }
}
