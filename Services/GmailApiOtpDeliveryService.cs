
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Services;
using MimeKit;

namespace SaigonBite.Services
{
    public class GmailApiOtpDeliveryService : IOtpDeliveryService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<GmailApiOtpDeliveryService> _logger;

        public GmailApiOtpDeliveryService(
            IConfiguration configuration,
            ILogger<GmailApiOtpDeliveryService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public bool IsAvailable =>
            !string.IsNullOrWhiteSpace(
                _configuration["GmailApi:ClientId"]) &&
            !string.IsNullOrWhiteSpace(
                _configuration["GmailApi:ClientSecret"]) &&
            !string.IsNullOrWhiteSpace(
                _configuration["GmailApi:RefreshToken"]) &&
            !string.IsNullOrWhiteSpace(
                _configuration["GmailApi:SenderEmail"]);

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
                    "Gmail API configuration is incomplete.");
            }

            if (!MailboxAddress.TryParse(
                destination, out var recipient))
            {
                throw new InvalidOperationException(
                    "Invalid email address.");
            }

            using var flow = new GoogleAuthorizationCodeFlow(
                new GoogleAuthorizationCodeFlow.Initializer
                {
                    ClientSecrets = new ClientSecrets
                    {
                        ClientId =
                            _configuration["GmailApi:ClientId"],

                        ClientSecret =
                            _configuration["GmailApi:ClientSecret"]
                    },

                    Scopes = new[]
                    {
                        GmailService.Scope.GmailSend
                    }
                });

            var credential = new UserCredential(
                flow,
                "saigonbite",
                new TokenResponse
                {
                    RefreshToken =
                        _configuration["GmailApi:RefreshToken"]
                });

            using var gmail = new GmailService(
                new BaseClientService.Initializer
                {
                    HttpClientInitializer = credential,
                    ApplicationName = "SaigonBite"
                });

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

            message.From.Add(new MailboxAddress(
                _configuration["GmailApi:SenderName"]
                    ?? "SaigonBite",
                _configuration["GmailApi:SenderEmail"]!));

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

            using var stream = new MemoryStream();

            await message.WriteToAsync(
                stream,
                cancellationToken);

            string raw = Convert.ToBase64String(
                    stream.ToArray())
                .Replace("+", "-")
                .Replace("/", "_")
                .TrimEnd('=');

            var gmailMessage = new Message
            {
                Raw = raw
            };

            try
            {
                await gmail.Users.Messages
                    .Send(gmailMessage, "me")
                    .ExecuteAsync(cancellationToken);

                _logger.LogInformation(
                    "Gmail API accepted OTP email for UserId {UserId}, Purpose {Purpose}",
                    userId,
                    purpose);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Gmail API delivery failed for UserId {UserId}. Error type: {ErrorType}",
                    userId,
                    ex.GetType().Name);

                throw;
            }
        }
    }
}
