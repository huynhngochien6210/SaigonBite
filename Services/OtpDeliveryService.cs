
using MimeKit;

namespace SaigonBite.Services
{
    public class OtpDeliveryService : IOtpDeliveryService
    {
        private readonly GmailOtpDeliveryService _gmailDelivery;

        public OtpDeliveryService(
            GmailOtpDeliveryService gmailDelivery)
        {
            _gmailDelivery = gmailDelivery;
        }

        public bool IsAvailable =>
            _gmailDelivery.IsAvailable;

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
                if (!_gmailDelivery.IsAvailable)
                {
                    throw new InvalidOperationException(
                        "Email OTP is not configured.");
                }

                await _gmailDelivery.SendAsync(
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
