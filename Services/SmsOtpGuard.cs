using Microsoft.EntityFrameworkCore;
using SaigonBite.Data;
using SaigonBite.Enums;

namespace SaigonBite.Services;

public class SmsOtpGuard
{
    private readonly ApplicationDbContext _context;
    private readonly ITwilioVerifyService _smsProvider;

    private const int IsolationMinutes = 10;

    public SmsOtpGuard(
        ApplicationDbContext context,
        ITwilioVerifyService smsProvider)
    {
        _context = context;
        _smsProvider = smsProvider;
    }

    public async Task<bool> CanSendAsync(
        int userId,
        string purpose)
    {
        // Validate request
        if (userId <= 0 ||
            (purpose != "Registration" &&
             purpose != "PasswordReset" &&
             purpose != "Reactivation"))
        {
            return false;
        }

        // SMS Simulation generates independent OTP challenges.
        // No waiting period between different OTP purposes.
        if (_smsProvider is SimulatedSmsVerifyService &&
            _smsProvider.IsAvailable)
        {
            return true;
        }

        // Keep isolation period for real SMS providers.
        DateTime cutoff = DateTime.UtcNow
            .AddMinutes(-IsolationMinutes);

        bool registrationExists =
            await _context.VerificationCodes.AnyAsync(v =>
                v.UserId == userId &&
                v.Purpose == VerificationPurpose.Registration &&
                v.CreatedAt >= cutoff);

        bool reactivationExists =
            await _context.VerificationCodes.AnyAsync(v =>
                v.UserId == userId &&
                v.Purpose == VerificationPurpose.Reactivation &&
                v.CreatedAt >= cutoff);

        bool passwordResetExists =
            await _context.PasswordResets.AnyAsync(r =>
                r.UserId == userId &&
                r.CreatedAt >= cutoff);

        return purpose switch
        {
            "Registration" =>
                !reactivationExists &&
                !passwordResetExists,

            "PasswordReset" =>
                !registrationExists &&
                !reactivationExists,

            "Reactivation" =>
                !registrationExists &&
                !passwordResetExists,

            _ => false
        };
    }
}