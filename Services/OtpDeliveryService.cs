
using MimeKit;

namespace SaigonBite.Services
{
    public class OtpDeliveryService : IOtpDeliveryService
    {
        private readonly GmailOtpDeliveryService _gmailDelivery;

        private readonly GmailApiOtpDeliveryService _gmailApiDelivery;

        private readonly IConfiguration _configuration;

        public OtpDeliveryService(
            GmailOtpDeliveryService gmailDelivery,
            GmailApiOtpDeliveryService gmailApiDelivery,
            IConfiguration configuration)
        {
            _gmailDelivery = gmailDelivery;
            _gmailApiDelivery = gmailApiDelivery;
            _configuration = configuration;
        }

        private IOtpDeliveryService EmailProvider =>
            _configuration.GetValue<bool>("GmailApi:Enabled")
                ? _gmailApiDelivery
                : _gmailDelivery;

        public bool IsAvailable =>
            EmailProvider.IsAvailable;

        public async Task SendAsync(
            int userId,
            string destination,
            string purpose,
            string code,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new InvalidOperationException(
                    "OTP destination is missing.");
            }

            if (destination.Contains('@') &&
                MailboxAddress.TryParse(destination, out _))
            {
                if (!EmailProvider.IsAvailable)
                {
                    throw new InvalidOperationException(
                        "Email OTP is not configured.");
                }

                await EmailProvider.SendAsync(
                    userId,
                    destination,
                    purpose,
                    code,
                    cancellationToken);

                return;
            }

            throw new InvalidOperationException(
                "SMS OTP must use TwilioVerifyService.");
        }
    }
}
