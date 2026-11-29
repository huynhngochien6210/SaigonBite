
using Twilio.Clients;
using Twilio.Rest.Verify.V2.Service;
using System.Text.RegularExpressions;

namespace SaigonBite.Services
{
    public class TwilioVerifyService : ITwilioVerifyService
    {
        private readonly IConfiguration _configuration;

        private readonly ILogger<TwilioVerifyService> _logger;

        public TwilioVerifyService(
            IConfiguration configuration,
            ILogger<TwilioVerifyService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        private string AccountSid =>
            _configuration["Twilio:AccountSid"] ?? "";

        private string AuthToken =>
            _configuration["Twilio:AuthToken"] ?? "";

        private string ServiceSid =>
            _configuration["Twilio:VerifyServiceSid"] ?? "";

        public bool IsAvailable =>
            AccountSid.StartsWith("AC") &&
            AccountSid.Length == 34 &&
            !string.IsNullOrWhiteSpace(AuthToken) &&
            ServiceSid.StartsWith("VA") &&
            ServiceSid.Length == 34;

        // Convert Vietnamese phone number to E.164
        private static string NormalizePhoneNumber(
            string phoneNumber)
        {
            phoneNumber = phoneNumber.Trim();

            if (Regex.IsMatch(
                phoneNumber, @"^0[35789][0-9]{8}$"))
            {
                return "+84" + phoneNumber.Substring(1);
            }

            if (Regex.IsMatch(
                phoneNumber, @"^\+84[35789][0-9]{8}$"))
            {
                return phoneNumber;
            }

            throw new ArgumentException(
                "Invalid Vietnamese phone number.");
        }

        private TwilioRestClient CreateClient()
        {
            if (!IsAvailable)
            {
                throw new InvalidOperationException(
                    "Twilio configuration is incomplete.");
            }

            return new TwilioRestClient(
                AccountSid,
                AuthToken);
        }

        // ==========================================
        // Send SMS OTP
        // ==========================================

        public async Task<string> SendCodeAsync(
            string phoneNumber)
        {
            string destination =
                NormalizePhoneNumber(phoneNumber);

            try
            {
                var verification =
                    await VerificationResource.CreateAsync(
                        pathServiceSid: ServiceSid,
                        to: destination,
                        channel: "sms",
                        client: CreateClient()
                    );

                if (verification.Status != "pending" ||
                    string.IsNullOrWhiteSpace(verification.Sid))
                {
                    throw new InvalidOperationException(
                        "Unable to initiate SMS verification.");
                }

                _logger.LogInformation(
                    "Twilio SMS verification initiated.");

                return verification.Sid;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Twilio SMS delivery failed. Type: {ErrorType}",
                    ex.GetType().Name);

                throw;
            }
        }

        // ==========================================
        // Verify SMS OTP
        // ==========================================

        public async Task<bool> VerifyCodeAsync(
            string phoneNumber,
            string verificationSid,
            string code)
        {
            if (string.IsNullOrWhiteSpace(code) ||
                !Regex.IsMatch(code, @"^[0-9]{6}$"))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(verificationSid) ||
                !verificationSid.StartsWith("VE"))
            {
                return false;
            }

            string destination =
                NormalizePhoneNumber(phoneNumber);

            try
            {
                var result =
                    await VerificationCheckResource.CreateAsync(
                        pathServiceSid: ServiceSid,
                        verificationSid: verificationSid,
                        code: code,
                        client: CreateClient()
                    );

                return result.Status == "approved" &&
                       result.Valid == true &&
                       result.To == destination;
            }
            catch (Twilio.Exceptions.ApiException ex)
                when (ex.Status == 404)
            {
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Twilio verification failed. Type: {ErrorType}",
                    ex.GetType().Name);

                throw;
            }
        }
    }
}
