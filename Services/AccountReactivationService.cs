using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SaigonBite.Data;
using SaigonBite.Enums;
using SaigonBite.Models;

namespace SaigonBite.Services;

public class AccountReactivationService
    : IAccountReactivationService
{
    private readonly ApplicationDbContext _context;
    private readonly IOtpDeliveryService _otpDelivery;

    private readonly ITwilioVerifyService _twilioVerify;
    private readonly SmsOtpGuard _smsOtpGuard;
    private readonly byte[] _secretKey;

    private const int ExpirationMinutes = 5;
    private const int MaxFailedAttempts = 5;
    private const int ResendSeconds = 60;
    private const int MaxRequestsPerHour = 5;

    // ==========================================
    // 1. DEPENDENCY INJECTION
    // ==========================================

    
public AccountReactivationService(
    ApplicationDbContext context,
    IConfiguration configuration,
    IOtpDeliveryService otpDelivery,
    ITwilioVerifyService twilioVerify,
    SmsOtpGuard smsOtpGuard)
{
    _context = context;
    _otpDelivery = otpDelivery;
    _twilioVerify = twilioVerify;
    _smsOtpGuard = smsOtpGuard;

    string secretKey =
        configuration["Otp:SecretKey"]
        ?? throw new InvalidOperationException(
            "OTP secret key is not configured.");

    _secretKey = Convert.FromBase64String(secretKey);

    if (_secretKey.Length < 32)
    {
        throw new InvalidOperationException(
            "OTP secret key must contain at least 32 bytes.");
    }
}


    // ==========================================
    // 2. CHECK REACTIVATION ELIGIBILITY
    // ==========================================

    private static bool CanReactivate(
        UserAccount? user,
        DateTime deactivatedAt)
    {
        return user != null &&
               user.Role == UserRole.Customer &&
               !user.IsActive &&
               user.IsVerified &&
               user.DeactivationReason ==
                   DeactivationReason.SelfDeactivated &&
               user.DeactivatedAt == deactivatedAt &&
               (
                   user.AccountType == AccountType.LocalCustomer ||
                   user.AccountType == AccountType.ForeignTourist
               );
    }

    // ==========================================
    // 3. GENERATE REACTIVATION OTP
    // ==========================================

    
public async Task<(bool Success, string Message)>
    SendCodeAsync(
        int userId,
        DateTime deactivatedAt)
{
    int verificationId;
    bool isLocal;
    string destination;
    string otp;
    string securityStamp;

    await using (var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable))
    {
        var user = await _context.UserAccounts
            .Include(u => u.LocalCustomer)
            .Include(u => u.ForeignTourist)
            .FirstOrDefaultAsync(u => u.UserId == userId);

        if (user == null ||
            !CanReactivate(user, deactivatedAt))
        {
            return (false,
                "This account is not eligible for reactivation.");
        }

        isLocal =
            user.AccountType == AccountType.LocalCustomer;

        securityStamp = user.SecurityStamp;

        if (isLocal)
        {
            if (!_twilioVerify.IsAvailable)
            {
                return (false,
                    "SMS verification is not configured.");
            }

            if (!await _smsOtpGuard.CanSendAsync(
                userId, "Reactivation"))
            {
                return (false,
                    "Please wait before requesting another verification.");
            }
        }
        else if (!_otpDelivery.IsAvailable)
        {
            return (false,
                "Email verification is unavailable.");
        }

        destination = isLocal
            ? user.LocalCustomer?.PhoneNumber ?? ""
            : user.ForeignTourist?.Email ?? "";

        if (string.IsNullOrWhiteSpace(destination))
        {
            return (false,
                "Invalid OTP destination.");
        }

        DateTime now = DateTime.UtcNow;

        var latestCode =
            await _context.VerificationCodes
                .Where(v =>
                    v.UserId == userId &&
                    v.Purpose ==
                        VerificationPurpose.Reactivation)
                .OrderByDescending(v => v.CreatedAt)
                .ThenByDescending(v => v.VerificationId)
                .FirstOrDefaultAsync();

        if (latestCode != null &&
            now < latestCode.CreatedAt
                .AddSeconds(ResendSeconds))
        {
            return (false,
                "Please wait 60 seconds before requesting another code.");
        }

        int recentRequests =
            await _context.VerificationCodes.CountAsync(v =>
                v.UserId == userId &&
                v.Purpose ==
                    VerificationPurpose.Reactivation &&
                v.CreatedAt >= now.AddHours(-1));

        if (recentRequests >= MaxRequestsPerHour)
        {
            return (false,
                "Too many reactivation requests. Please try again later.");
        }

        var oldCodes =
            await _context.VerificationCodes
                .Where(v =>
                    v.UserId == userId &&
                    v.Purpose ==
                        VerificationPurpose.Reactivation &&
                    !v.IsUsed)
                .ToListAsync();

        foreach (var oldCode in oldCodes)
        {
            oldCode.IsUsed = true;
        }

        otp = isLocal
            ? string.Empty
            : RandomNumberGenerator
                .GetInt32(0, 1000000)
                .ToString("D6");

        var verificationCode = new VerificationCode
        {
            UserId = userId,

            Purpose =
                VerificationPurpose.Reactivation,

            CodeHash = isLocal
                ? "TWILIO_PENDING"
                : HashCode(
                    userId,
                    deactivatedAt,
                    otp),

            TwilioVerificationSid = null,

            CreatedAt = now,

            ExpiresAt =
                now.AddMinutes(ExpirationMinutes),

            IsUsed = true,

            FailedAttempts = 0
        };

        _context.VerificationCodes.Add(
            verificationCode);

        await _context.SaveChangesAsync();

        verificationId =
            verificationCode.VerificationId;

        await transaction.CommitAsync();
    }

    string? twilioSid = null;

    try
    {
        if (isLocal)
        {
            twilioSid =
                await _twilioVerify.SendCodeAsync(
                    destination);
        }
        else
        {
            await _otpDelivery.SendAsync(
                userId,
                destination,
                "Reactivation",
                otp);
        }
    }
    catch (Exception ex)
{
    Console.WriteLine("[REACTIVATION ERROR]");
    Console.WriteLine(ex.GetType().FullName);
    Console.WriteLine(ex.Message);
    Console.WriteLine(ex.StackTrace);

    return (false,
        "Unable to send reactivation code. Please try again later.");
}

    _context.ChangeTracker.Clear();

    await using var finalizeTransaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var currentUser = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .Include(u => u.ForeignTourist)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    var currentCode =
        await _context.VerificationCodes
            .Where(v =>
                v.UserId == userId &&
                v.Purpose ==
                    VerificationPurpose.Reactivation)
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.VerificationId)
            .FirstOrDefaultAsync();

    if (currentUser == null ||
        !CanReactivate(currentUser, deactivatedAt) ||
        currentUser.SecurityStamp != securityStamp ||
        currentUser.AccountType !=
            (isLocal
                ? AccountType.LocalCustomer
                : AccountType.ForeignTourist) ||
        currentCode == null ||
        currentCode.VerificationId != verificationId ||
        currentCode.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Reactivation request is no longer valid.");
    }

    string currentDestination = isLocal
        ? currentUser.LocalCustomer?.PhoneNumber ?? ""
        : currentUser.ForeignTourist?.Email ?? "";

    if (currentDestination != destination)
    {
        return (false,
            "Verification destination has changed.");
    }

    if (isLocal)
    {
        if (string.IsNullOrWhiteSpace(twilioSid))
        {
            return (false,
                "Invalid SMS verification request.");
        }

        bool usedForOtherPurpose =
            await _context.VerificationCodes.AnyAsync(v =>
                v.TwilioVerificationSid == twilioSid &&
                (v.UserId != userId ||
                 v.Purpose !=
                    VerificationPurpose.Reactivation ||
                 v.CreatedAt < deactivatedAt))
            ||
            await _context.PasswordResets.AnyAsync(r =>
                r.TwilioVerificationSid == twilioSid);

        if (usedForOtherPurpose)
        {
            return (false,
                "Please wait before requesting another verification.");
        }

        currentCode.TwilioVerificationSid =
            twilioSid;

        currentCode.CodeHash = "TWILIO";
    }

    currentCode.IsUsed = false;

    await _context.SaveChangesAsync();

    await finalizeTransaction.CommitAsync();

    return (true,
        "Reactivation code sent successfully.");
}


    // ==========================================
    // 4. VERIFY REACTIVATION OTP
    // ==========================================

    
public async Task<(bool Success, string Message)>
    VerifyCodeAsync(
        int userId,
        DateTime deactivatedAt,
        string code)
{
    if (string.IsNullOrEmpty(code) ||
        !Regex.IsMatch(code, @"\A[0-9]{6}\z"))
    {
        return (false,
            "Please enter a valid 6-digit code.");
    }

    int verificationId;
    int attempt;
    string sid;
    string phone;
    string securityStamp;

    await using (var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable))
    {
        var user = await _context.UserAccounts
            .Include(u => u.LocalCustomer)
            .FirstOrDefaultAsync(u => u.UserId == userId);

        if (user == null ||
            !CanReactivate(user, deactivatedAt))
        {
            return (false,
                "This account is not eligible for reactivation.");
        }

        var verificationCode =
            await _context.VerificationCodes
                .Where(v =>
                    v.UserId == userId &&
                    v.Purpose ==
                        VerificationPurpose.Reactivation &&
                    v.CreatedAt >= deactivatedAt)
                .OrderByDescending(v => v.CreatedAt)
                .ThenByDescending(v => v.VerificationId)
                .FirstOrDefaultAsync();

        if (verificationCode == null)
        {
            return (false,
                "Reactivation code was not found.");
        }

        if (verificationCode.FailedAttempts >=
            MaxFailedAttempts)
        {
            return (false,
                "Too many failed attempts. Request a new code.");
        }

        if (verificationCode.IsUsed)
        {
            return (false,
                "Reactivation code is no longer valid.");
        }

        if (verificationCode.ExpiresAt <=
            DateTime.UtcNow)
        {
            return (false,
                "Verification code has expired.");
        }

        bool isLocal =
            user.AccountType == AccountType.LocalCustomer;

        // Foreign Tourist: verify email OTP
        if (!isLocal)
        {
            if (user.AccountType !=
                    AccountType.ForeignTourist ||
                verificationCode.TwilioVerificationSid
                    != null)
            {
                return (false,
                    "Invalid verification request.");
            }

            string inputHash = HashCode(
                userId,
                deactivatedAt,
                code);

            bool valid =
                CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(inputHash),
                    Encoding.UTF8.GetBytes(
                        verificationCode.CodeHash));

            if (!valid)
            {
                verificationCode.FailedAttempts++;

                int remaining =
                    MaxFailedAttempts -
                    verificationCode.FailedAttempts;

                if (remaining <= 0)
                {
                    verificationCode.IsUsed = true;
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return (false,
                    $"Incorrect reactivation code. Remaining attempts: {remaining}.");
            }

            await ReactivateUserAsync(
                user,
                verificationCode);

            await transaction.CommitAsync();

            return (true,
                "Your account has been reactivated successfully.");
        }

        // Local Customer: verify SMS OTP
        sid =
            verificationCode.TwilioVerificationSid ?? "";

        phone =
            user.LocalCustomer?.PhoneNumber ?? "";

        if (!_twilioVerify.IsAvailable ||
            string.IsNullOrWhiteSpace(sid) ||
            string.IsNullOrWhiteSpace(phone) ||
            verificationCode.CodeHash != "TWILIO")
        {
            return (false,
                "Please request a new SMS verification code.");
        }

        verificationId =
            verificationCode.VerificationId;

        securityStamp = user.SecurityStamp;

        verificationCode.FailedAttempts++;

        attempt =
            verificationCode.FailedAttempts;

        await _context.SaveChangesAsync();

        await transaction.CommitAsync();
    }

    bool isValid;

    try
    {
        isValid =
            await _twilioVerify.VerifyCodeAsync(
                phone,
                sid,
                code);
    }
    catch (Exception)
    {
        return (false,
            "SMS verification is temporarily unavailable.");
    }

    _context.ChangeTracker.Clear();

    await using var finalizeTransaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var currentUser = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    var currentCode =
        await _context.VerificationCodes
            .Where(v =>
                v.UserId == userId &&
                v.Purpose ==
                    VerificationPurpose.Reactivation &&
                v.CreatedAt >= deactivatedAt)
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.VerificationId)
            .FirstOrDefaultAsync();

    if (currentUser == null ||
        !CanReactivate(currentUser, deactivatedAt) ||
        currentUser.AccountType !=
            AccountType.LocalCustomer ||
        currentUser.SecurityStamp != securityStamp ||
        currentUser.LocalCustomer?.PhoneNumber != phone ||
        currentCode == null ||
        currentCode.VerificationId != verificationId ||
        currentCode.TwilioVerificationSid != sid ||
        currentCode.IsUsed ||
        currentCode.FailedAttempts != attempt ||
        currentCode.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Reactivation request is no longer valid.");
    }

    if (!isValid)
    {
        int remaining =
            MaxFailedAttempts -
            currentCode.FailedAttempts;

        if (remaining <= 0)
        {
            currentCode.IsUsed = true;
        }

        await _context.SaveChangesAsync();

        await finalizeTransaction.CommitAsync();

        return (false,
            $"Incorrect or expired code. Remaining attempts: {remaining}.");
    }

    await ReactivateUserAsync(
        currentUser,
        currentCode);

    await finalizeTransaction.CommitAsync();

    return (true,
        "Your account has been reactivated successfully.");
}

private async Task ReactivateUserAsync(
    UserAccount user,
    VerificationCode verificationCode)
{
    DateTime now = DateTime.UtcNow;

    user.IsActive = true;

    user.DeactivatedAt = null;

    user.DeactivationReason = null;

    // Revoke previous authentication sessions
    user.SecurityStamp =
        Guid.NewGuid().ToString("N");

    user.UpdatedAt = now;

    // Invalidate all remaining verification codes
    var verificationCodes =
        await _context.VerificationCodes
            .Where(v =>
                v.UserId == user.UserId &&
                !v.IsUsed)
            .ToListAsync();

    foreach (var item in verificationCodes)
    {
        item.IsUsed = true;
    }

    // Invalidate all remaining password resets
    var passwordResets =
        await _context.PasswordResets
            .Where(r =>
                r.UserId == user.UserId &&
                !r.IsUsed)
            .ToListAsync();

    foreach (var reset in passwordResets)
    {
        reset.IsUsed = true;
    }

    verificationCode.IsUsed = true;

    await _context.SaveChangesAsync();
}


    // ==========================================
    // 5. HASH REACTIVATION OTP
    // ==========================================

    private string HashCode(
        int userId,
        DateTime deactivatedAt,
        string code)
    {
        string value =
            $"reactivation:{userId}:{deactivatedAt.Ticks}:{code}";

        using var hmac =
            new HMACSHA256(_secretKey);

        byte[] hash = hmac.ComputeHash(
            Encoding.UTF8.GetBytes(value));

        return Convert.ToBase64String(hash);
    }
}