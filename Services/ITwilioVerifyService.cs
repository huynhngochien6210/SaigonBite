namespace SaigonBite.Services
{
    public interface ITwilioVerifyService
    {
        bool IsAvailable { get; }

        Task<string> SendCodeAsync(
            string phoneNumber);

        Task<bool> VerifyCodeAsync(
            string phoneNumber,
            string verificationSid,
            string code);
    }
}