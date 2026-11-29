
using System.Data;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.ComponentModel.DataAnnotations;

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

using SaigonBite.Data;
using SaigonBite.Enums;
using SaigonBite.Models;
using SaigonBite.ViewModels;

namespace SaigonBite.Services;

public class PasswordResetService : IPasswordResetService
{
    private readonly ApplicationDbContext _context;

    private readonly IPasswordHasher<UserAccount>
        _passwordHasher;

    private readonly IOtpDeliveryService _otpDelivery;

    private readonly ITwilioVerifyService _twilioVerify;
    private readonly SmsOtpGuard _smsOtpGuard;
    private readonly byte[] _secretKey;

    private const int ExpirationMinutes = 5;
    private const int TokenExpirationMinutes = 10;
    private const int MaxFailedAttempts = 5;
    private const int ResendSeconds = 60;
    private const int MaxRequestsPerHour = 5;


    // ==========================================
    // 1. DEPENDENCY INJECTION
    // ==========================================

    
public PasswordResetService(
    ApplicationDbContext context,
    IPasswordHasher<UserAccount> passwordHasher,
    IConfiguration configuration,
    IOtpDeliveryService otpDelivery,
    ITwilioVerifyService twilioVerify,
    SmsOtpGuard smsOtpGuard)
{
    _context = context;
    _passwordHasher = passwordHasher;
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
    // 2. REQUEST PASSWORD RESET
    // ==========================================

    public async Task<(bool Success, string Message, int? UserId)>
        RequestResetAsync(ForgotPasswordViewModel model)
    {
        string? validationError = ValidateModel(model);

        if (validationError != null)
        {
            return (false, validationError, null);
        }

        var query = _context.UserAccounts
            .AsNoTracking()
            .Where(u =>
                u.Role == UserRole.Customer &&
                u.IsActive &&
                u.IsVerified);

        UserAccount? user;

        if (model.RecoveryMethod == "local")
        {
            string phone = model.Phone!.Trim();

            user = await query.FirstOrDefaultAsync(u =>
                u.AccountType == AccountType.LocalCustomer &&
                u.LocalCustomer != null &&
                u.LocalCustomer.PhoneNumber == phone);
        }
        else
        {
            string email = model.Email!
                .Trim()
                .ToLowerInvariant();

            user = await query.FirstOrDefaultAsync(u =>
                u.AccountType == AccountType.ForeignTourist &&
                u.ForeignTourist != null &&
                u.ForeignTourist.Email == email);
        }

        if (user == null)
        {
            return (
                true,
                "If the account is eligible, a verification code will be generated.",
                null
            );
        }

        return (
            true,
            "Password reset requested.",
            user.UserId
        );
    }


    // ==========================================
    // 3. GENERATE PASSWORD RESET OTP
    // ==========================================

    
public async Task<(bool Success, string Message)>
    SendCodeAsync(int userId)
{
    int resetId;
    string destination;
    string otp;
    bool isLocal;
    string securityStamp;

    await using (var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable))
    {
        var user = await FindEligibleUserAsync(userId);

        if (user == null)
        {
            return (false, "Invalid reset request.");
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
                userId, "PasswordReset"))
            {
                return (false,
                    "Please wait before requesting another verification.");
            }
        }
        else if (
            user.AccountType != AccountType.ForeignTourist ||
            !_otpDelivery.IsAvailable)
        {
            return (false,
                "Email verification is unavailable.");
        }

        destination = isLocal
            ? user.LocalCustomer?.PhoneNumber ?? ""
            : user.ForeignTourist?.Email ?? "";

        if (string.IsNullOrWhiteSpace(destination))
        {
            return (false, "Invalid OTP destination.");
        }

        DateTime now = DateTime.UtcNow;

        var latestReset = await _context.PasswordResets
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.ResetId)
            .FirstOrDefaultAsync();

        if (latestReset != null &&
            now < latestReset.CreatedAt.AddSeconds(
                ResendSeconds))
        {
            return (false,
                "Please wait 60 seconds before requesting another code.");
        }

        int recentRequests =
            await _context.PasswordResets.CountAsync(r =>
                r.UserId == userId &&
                r.CreatedAt >= now.AddHours(-1));

        if (recentRequests >= MaxRequestsPerHour)
        {
            return (false,
                "Too many password reset requests. Please try again later.");
        }

        var previousResets = await _context.PasswordResets
            .Where(r =>
                r.UserId == userId &&
                !r.IsUsed)
            .ToListAsync();

        foreach (var previous in previousResets)
        {
            previous.IsUsed = true;
        }

        otp = isLocal
            ? string.Empty
            : RandomNumberGenerator
                .GetInt32(0, 1000000)
                .ToString("D6");

        var reset = new PasswordReset
        {
            UserId = userId,
            CodeHash = isLocal
                ? "TWILIO_PENDING"
                : "EMAIL_PENDING",

            TwilioVerificationSid = null,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(ExpirationMinutes),

            IsUsed = true,
            FailedAttempts = 0
        };

        _context.PasswordResets.Add(reset);

        await _context.SaveChangesAsync();

        resetId = reset.ResetId;

        if (!isLocal)
        {
            reset.CodeHash = HashOtp(
                userId,
                resetId,
                otp);

            await _context.SaveChangesAsync();
        }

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
                "PasswordReset",
                otp);
        }
    }
    catch (Exception)
    {
        return (false,
            "Unable to send verification code. Please try again later.");
    }

    _context.ChangeTracker.Clear();

    await using var finalizeTransaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var currentUser =
        await FindEligibleUserAsync(userId);

    var currentReset = await _context.PasswordResets
        .Where(r => r.UserId == userId)
        .OrderByDescending(r => r.CreatedAt)
        .ThenByDescending(r => r.ResetId)
        .FirstOrDefaultAsync();

    if (currentUser == null ||
        currentUser.SecurityStamp != securityStamp ||
        currentUser.AccountType !=
            (isLocal
                ? AccountType.LocalCustomer
                : AccountType.ForeignTourist) ||
        currentReset == null ||
        currentReset.ResetId != resetId ||
        currentReset.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Password reset request is no longer valid.");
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
                v.TwilioVerificationSid == twilioSid)
            ||
            await _context.PasswordResets.AnyAsync(r =>
                r.TwilioVerificationSid == twilioSid &&
                r.UserId != userId);

        if (usedForOtherPurpose)
        {
            return (false,
                "Please wait before requesting another verification.");
        }

        currentReset.TwilioVerificationSid = twilioSid;
        currentReset.CodeHash = "TWILIO";
    }

    currentReset.IsUsed = false;

    await _context.SaveChangesAsync();
    await finalizeTransaction.CommitAsync();

    return (true,
        "Verification code sent successfully.");
}



    // ==========================================
    // 4. VERIFY PASSWORD RESET OTP
    // ==========================================

    
public async Task<(bool Success, string Message, string? Token)>
    VerifyCodeAsync(int userId, string code)
{
    if (string.IsNullOrEmpty(code) ||
        !Regex.IsMatch(code, @"\A[0-9]{6}\z"))
    {
        return (false,
            "Please enter a valid 6-digit code.", null);
    }

    int resetId;
    int attempt;
    string sid;
    string phone;
    string securityStamp;

    await using (var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable))
    {
        var user = await FindEligibleUserAsync(userId);

        if (user == null)
        {
            return (false,
                "Invalid reset request.", null);
        }

        var reset = await _context.PasswordResets
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.ResetId)
            .FirstOrDefaultAsync();

        if (reset == null)
        {
            return (false,
                "Verification code was not found.", null);
        }

        if (reset.FailedAttempts >= MaxFailedAttempts)
        {
            return (false,
                "Too many failed attempts. Request a new code.",
                null);
        }

        if (reset.IsUsed || reset.VerifiedAt.HasValue)
        {
            return (false,
                "Verification code is no longer valid.", null);
        }

        DateTime now = DateTime.UtcNow;

        if (reset.ExpiresAt <= now)
        {
            return (false,
                "Verification code has expired.", null);
        }

        bool isLocal =
            user.AccountType == AccountType.LocalCustomer;

        // Foreign Tourist: verify email OTP locally
        if (!isLocal)
        {
            if (user.AccountType != AccountType.ForeignTourist ||
                reset.TwilioVerificationSid != null)
            {
                return (false,
                    "Invalid verification request.", null);
            }

            string inputHash = HashOtp(
                userId,
                reset.ResetId,
                code);

            bool valid = SecureEquals(
                inputHash,
                reset.CodeHash);

            if (!valid)
            {
                reset.FailedAttempts++;

                int remaining =
                    MaxFailedAttempts -
                    reset.FailedAttempts;

                if (remaining <= 0)
                {
                    reset.IsUsed = true;
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return (false,
                    $"Incorrect verification code. Remaining attempts: {remaining}.",
                    null);
            }

            string emailToken = Convert.ToHexString(
                RandomNumberGenerator.GetBytes(32));

            reset.VerifiedAt = now;
            reset.TokenHash = HashToken(emailToken);

            reset.TokenExpiresAt =
                now.AddMinutes(TokenExpirationMinutes);

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            return (true,
                "Verification successful.",
                emailToken);
        }

        // Local Customer: verify SMS using Twilio
        sid = reset.TwilioVerificationSid ?? "";

        phone = user.LocalCustomer?.PhoneNumber ?? "";

        if (!_twilioVerify.IsAvailable ||
            string.IsNullOrWhiteSpace(sid) ||
            string.IsNullOrWhiteSpace(phone) ||
            reset.CodeHash != "TWILIO")
        {
            return (false,
                "Please request a new SMS verification code.",
                null);
        }

        resetId = reset.ResetId;
        securityStamp = user.SecurityStamp;

        reset.FailedAttempts++;
        attempt = reset.FailedAttempts;

        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    bool isValid;

    try
    {
        isValid = await _twilioVerify.VerifyCodeAsync(
            phone,
            sid,
            code);
    }
    catch (Exception)
    {
        return (false,
            "SMS verification is temporarily unavailable.",
            null);
    }

    _context.ChangeTracker.Clear();

    await using var finalizeTransaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var currentUser =
        await FindEligibleUserAsync(userId);

    var currentReset = await _context.PasswordResets
        .Where(r => r.UserId == userId)
        .OrderByDescending(r => r.CreatedAt)
        .ThenByDescending(r => r.ResetId)
        .FirstOrDefaultAsync();

    if (currentUser == null ||
        currentUser.AccountType != AccountType.LocalCustomer ||
        currentUser.SecurityStamp != securityStamp ||
        currentUser.LocalCustomer?.PhoneNumber != phone ||
        currentReset == null ||
        currentReset.ResetId != resetId ||
        currentReset.TwilioVerificationSid != sid ||
        currentReset.IsUsed ||
        currentReset.VerifiedAt.HasValue ||
        currentReset.FailedAttempts != attempt ||
        currentReset.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Password reset request is no longer valid.",
            null);
    }

    if (!isValid)
    {
        int remaining =
            MaxFailedAttempts -
            currentReset.FailedAttempts;

        if (remaining <= 0)
        {
            currentReset.IsUsed = true;
        }

        await _context.SaveChangesAsync();
        await finalizeTransaction.CommitAsync();

        return (false,
            $"Incorrect or expired code. Remaining attempts: {remaining}.",
            null);
    }

    DateTime verifiedAt = DateTime.UtcNow;

    string token = Convert.ToHexString(
        RandomNumberGenerator.GetBytes(32));

    currentReset.VerifiedAt = verifiedAt;
    currentReset.TokenHash = HashToken(token);

    currentReset.TokenExpiresAt =
        verifiedAt.AddMinutes(TokenExpirationMinutes);

    await _context.SaveChangesAsync();
    await finalizeTransaction.CommitAsync();

    return (true,
        "Verification successful.",
        token);
}



    // ==========================================
    // 5. RESET PASSWORD
    // ==========================================

   public async Task<(bool Success, string Message)>
    ResetPasswordAsync(
        int userId,
        string token,
        ResetPasswordViewModel model)
{
    string? validationError = ValidateModel(model);

    if (validationError != null)
    {
        return (false, validationError);
    }

    if (string.IsNullOrEmpty(token) ||
        token.Length != 64)
    {
        return (
            false,
            "Invalid password reset token."
        );
    }

    await using var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var user = await FindEligibleUserAsync(userId);

    if (user == null)
    {
        return (
            false,
            "Invalid reset request."
        );
    }

    string tokenHash = HashToken(token);

    var reset = await _context.PasswordResets
        .FirstOrDefaultAsync(r =>
            r.UserId == userId &&
            r.TokenHash == tokenHash &&
            !r.IsUsed);
    Console.WriteLine("[RESET DEBUG] Reset found: " + (reset != null));

    Console.WriteLine("[RESET DEBUG] VerifiedAt: " + reset?.VerifiedAt);

    Console.WriteLine("[RESET DEBUG] TokenExpiresAt: " + reset?.TokenExpiresAt);

    Console.WriteLine("[RESET DEBUG] Current UTC: " + DateTime.UtcNow);

    Console.WriteLine("[RESET DEBUG] IsUsed: " + reset?.IsUsed);
    if (reset == null ||
        !reset.VerifiedAt.HasValue ||
        !reset.TokenExpiresAt.HasValue)
    {
        return (
            false,
            "Invalid or used password reset token."
        );
    }

    if (reset.TokenExpiresAt.Value <= DateTime.UtcNow)
    {
        return (
            false,
            "Password reset session has expired."
        );
    }

    // Prevent reuse of current password
    var passwordResult =
        _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            model.NewPassword);

    Console.WriteLine(
    "[RESET DEBUG] Password comparison: " + passwordResult);

    if (passwordResult !=
        PasswordVerificationResult.Failed)
    {
        return (
            false,
            "New password must differ from current password."
        );
    }

    // Hash new password
    user.PasswordHash =
        _passwordHasher.HashPassword(
            user,
            model.NewPassword);

    // Revoke all existing authentication cookies
    user.SecurityStamp =
        Guid.NewGuid().ToString("N");

    user.UpdatedAt = DateTime.UtcNow;

    // Invalidate all remaining reset requests
var activeResets = await _context.PasswordResets
    .Where(r =>
        r.UserId == userId &&
        !r.IsUsed)
    .ToListAsync();

foreach (var activeReset in activeResets)
{
    activeReset.IsUsed = true;
}

await _context.SaveChangesAsync();

await transaction.CommitAsync();

return (
    true,
    "Password reset successfully."
);
}


    // ==========================================
    // 6. FIND ELIGIBLE CUSTOMER
    // ==========================================

    private Task<UserAccount?> FindEligibleUserAsync(
        int userId)
    {
        return _context.UserAccounts
            .Include(u => u.LocalCustomer)
            .Include(u => u.ForeignTourist)
            .FirstOrDefaultAsync(u =>
                u.UserId == userId &&
                u.Role == UserRole.Customer &&
                u.IsActive &&
                u.IsVerified);
    }

    // ==========================================
    // 7. HASH OTP
    // ==========================================

    private string HashOtp(
        int userId,
        int resetId,
        string code)
    {
        string value =
            $"password-reset:{userId}:{resetId}:{code}";

        using var hmac =
            new HMACSHA256(_secretKey);

        byte[] hash = hmac.ComputeHash(
            Encoding.UTF8.GetBytes(value));

        return Convert.ToBase64String(hash);
    }


    // ==========================================
    // 8. HASH RESET TOKEN
    // ==========================================

    private static string HashToken(string token)
    {
        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(token));

        return Convert.ToHexString(hash);
    }


    // ==========================================
    // 9. SECURE HASH COMPARISON
    // ==========================================

    private static bool SecureEquals(
        string first,
        string second)
    {
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(first),
            Encoding.UTF8.GetBytes(second));
    }


    // ==========================================
    // 10. VALIDATE VIEW MODEL
    // ==========================================

    private static string? ValidateModel(object model)
    {
        var results = new List<ValidationResult>();

        bool valid = Validator.TryValidateObject(
            model,
            new ValidationContext(model),
            results,
            validateAllProperties: true);

        return valid
            ? null
            : results.FirstOrDefault()?.ErrorMessage
                ?? "Invalid input.";
    }
}
