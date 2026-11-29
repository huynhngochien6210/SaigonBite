using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SaigonBite.Data;
using SaigonBite.Enums;
using SaigonBite.Models;

namespace SaigonBite.Services;

public class VerificationService : IVerificationService
{
    private readonly ApplicationDbContext _context;
    private readonly IOtpDeliveryService _otpDelivery;
    private readonly ITwilioVerifyService _twilioVerify;

    private readonly SmsOtpGuard _smsOtpGuard;

    private readonly byte[] _secretKey;

    private const int ExpirationMinutes = 5;
    private const int MaxFailedAttempts = 5;
    private const int ResendSeconds = 60;

    public VerificationService(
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
    // 1. GENERATE AND SEND REGISTRATION OTP
    // ==========================================

    
public async Task<(bool Success, string Message)>
    SendCodeAsync(int userId)
{
    await using var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var user = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .Include(u => u.ForeignTourist)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    if (user == null ||
        !user.IsActive ||
        user.Role != UserRole.Customer)
    {
        return (false, "Invalid account.");
    }

    if (user.IsVerified)
    {
        return (false, "This account is already verified.");
    }

    bool isLocal =
        user.AccountType == AccountType.LocalCustomer;

    if (isLocal)
    {
        if (!_twilioVerify.IsAvailable)
        {
            return (false,
                "SMS verification is not configured.");
        }

        if (!await _smsOtpGuard.CanSendAsync(
            userId, "Registration"))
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

    string destination = isLocal
        ? user.LocalCustomer?.PhoneNumber ?? ""
        : user.ForeignTourist?.Email ?? "";

    if (string.IsNullOrWhiteSpace(destination))
    {
        return (false, "Invalid OTP destination.");
    }

    DateTime now = DateTime.UtcNow;

    var latestCode = await _context.VerificationCodes
        .Where(v =>
            v.UserId == userId &&
            v.Purpose == VerificationPurpose.Registration)
        .OrderByDescending(v => v.CreatedAt)
        .ThenByDescending(v => v.VerificationId)
        .FirstOrDefaultAsync();

    if (latestCode != null &&
        now < latestCode.CreatedAt.AddSeconds(ResendSeconds))
    {
        return (false,
            "Please wait 60 seconds before requesting another code.");
    }

    int recentRequests =
        await _context.VerificationCodes.CountAsync(v =>
            v.UserId == userId &&
            v.Purpose == VerificationPurpose.Registration &&
            v.CreatedAt >= now.AddHours(-1));

    if (recentRequests >= 5)
    {
        return (false,
            "Too many verification requests. Please try again later.");
    }

    var oldCodes = await _context.VerificationCodes
        .Where(v =>
            v.UserId == userId &&
            v.Purpose == VerificationPurpose.Registration &&
            !v.IsUsed)
        .ToListAsync();

    foreach (var oldCode in oldCodes)
    {
        oldCode.IsUsed = true;
    }

    string otp = isLocal
        ? string.Empty
        : RandomNumberGenerator
            .GetInt32(0, 1000000)
            .ToString("D6");

    var verificationCode = new VerificationCode
    {
        UserId = userId,
        Purpose = VerificationPurpose.Registration,

        CodeHash = isLocal
            ? "TWILIO_PENDING"
            : HashCode(userId, otp),

        TwilioVerificationSid = null,
        CreatedAt = now,
        ExpiresAt = now.AddMinutes(ExpirationMinutes),

        // Not usable until delivery succeeds
        IsUsed = true,

        FailedAttempts = 0
    };

    _context.VerificationCodes.Add(verificationCode);

    await _context.SaveChangesAsync();
    await transaction.CommitAsync();

    int verificationId =
        verificationCode.VerificationId;

    string? twilioSid = null;

    try
    {
        if (isLocal)
        {
            twilioSid =
                await _twilioVerify.SendCodeAsync(destination);
        }
        else
        {
            await _otpDelivery.SendAsync(
                userId,
                destination,
                "Registration",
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

    var currentUser = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .Include(u => u.ForeignTourist)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    var currentCode = await _context.VerificationCodes
        .Where(v =>
            v.UserId == userId &&
            v.Purpose == VerificationPurpose.Registration)
        .OrderByDescending(v => v.CreatedAt)
        .ThenByDescending(v => v.VerificationId)
        .FirstOrDefaultAsync();

    if (currentUser == null ||
        !currentUser.IsActive ||
        currentUser.IsVerified ||
        currentUser.Role != UserRole.Customer ||
        currentUser.AccountType != user.AccountType ||
        currentCode == null ||
        currentCode.VerificationId != verificationId ||
        currentCode.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Verification request is no longer valid.");
    }

    string currentDestination = isLocal
        ? currentUser.LocalCustomer?.PhoneNumber ?? ""
        : currentUser.ForeignTourist?.Email ?? "";

    if (currentDestination != destination)
    {
        return (false, "Verification destination has changed.");
    }

    if (isLocal)
    {
        if (string.IsNullOrWhiteSpace(twilioSid))
        {
            return (false, "Invalid SMS verification request.");
        }

        bool usedForOtherPurpose =
            await _context.VerificationCodes.AnyAsync(v =>
                v.TwilioVerificationSid == twilioSid &&
                (v.UserId != userId ||
                 v.Purpose != VerificationPurpose.Registration))
            ||
            await _context.PasswordResets.AnyAsync(r =>
                r.TwilioVerificationSid == twilioSid);

        if (usedForOtherPurpose)
        {
            return (false,
                "Please wait before requesting another verification.");
        }

        currentCode.TwilioVerificationSid = twilioSid;
        currentCode.CodeHash = "TWILIO";
    }

    currentCode.IsUsed = false;

    await _context.SaveChangesAsync();
    await finalizeTransaction.CommitAsync();

    return (true,
        "Verification code sent successfully.");
}


    // ==========================================
    // 2. VERIFY REGISTRATION OTP
    // ==========================================

    
public async Task<(bool Success, string Message)>
    VerifyCodeAsync(int userId, string code)
{
    if (string.IsNullOrEmpty(code) ||
        !Regex.IsMatch(code, @"\A[0-9]{6}\z"))
    {
        return (false,
            "Please enter a valid 6-digit code.");
    }

    await using var transaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var user = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    if (user == null ||
        !user.IsActive ||
        user.Role != UserRole.Customer)
    {
        return (false, "Invalid account.");
    }

    if (user.IsVerified)
    {
        return (false,
            "This account is already verified.");
    }

    var verificationCode =
        await _context.VerificationCodes
            .Where(v =>
                v.UserId == userId &&
                v.Purpose == VerificationPurpose.Registration)
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.VerificationId)
            .FirstOrDefaultAsync();

    if (verificationCode == null)
    {
        return (false,
            "Verification code was not found.");
    }

    if (verificationCode.FailedAttempts >= MaxFailedAttempts)
    {
        return (false,
            "Too many failed attempts. Request a new code.");
    }

    if (verificationCode.IsUsed)
    {
        return (false,
            "Verification code is no longer valid.");
    }

    if (verificationCode.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Verification code has expired.");
    }

    bool isLocal =
        user.AccountType == AccountType.LocalCustomer;

    if (!isLocal)
    {
        if (user.AccountType != AccountType.ForeignTourist ||
            verificationCode.TwilioVerificationSid != null)
        {
            return (false, "Invalid verification request.");
        }

        string inputHash = HashCode(userId, code);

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
                $"Incorrect verification code. Remaining attempts: {remaining}.");
        }

        verificationCode.IsUsed = true;
        user.IsVerified = true;
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
        await transaction.CommitAsync();

        return (true,
            "Account verified successfully.");
    }

    // Local Customer: Twilio verification
    string? sid =
        verificationCode.TwilioVerificationSid;

    string phone =
        user.LocalCustomer?.PhoneNumber ?? "";

    if (!_twilioVerify.IsAvailable ||
        string.IsNullOrWhiteSpace(sid) ||
        string.IsNullOrWhiteSpace(phone) ||
        verificationCode.CodeHash != "TWILIO")
    {
        return (false,
            "Please request a new SMS verification code.");
    }

    int verificationId =
        verificationCode.VerificationId;

    // Reserve an attempt before calling the provider
    verificationCode.FailedAttempts++;

    int attempt = verificationCode.FailedAttempts;

    await _context.SaveChangesAsync();
    await transaction.CommitAsync();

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
            "SMS verification is temporarily unavailable.");
    }

    _context.ChangeTracker.Clear();

    await using var finalizeTransaction =
        await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable);

    var currentUser = await _context.UserAccounts
        .Include(u => u.LocalCustomer)
        .FirstOrDefaultAsync(u => u.UserId == userId);

    var currentCode = await _context.VerificationCodes
        .Where(v =>
            v.UserId == userId &&
            v.Purpose == VerificationPurpose.Registration)
        .OrderByDescending(v => v.CreatedAt)
        .ThenByDescending(v => v.VerificationId)
        .FirstOrDefaultAsync();

    if (currentUser == null ||
        !currentUser.IsActive ||
        currentUser.IsVerified ||
        currentUser.Role != UserRole.Customer ||
        currentUser.AccountType != AccountType.LocalCustomer ||
        currentUser.LocalCustomer?.PhoneNumber != phone ||
        currentCode == null ||
        currentCode.VerificationId != verificationId ||
        currentCode.TwilioVerificationSid != sid ||
        currentCode.IsUsed ||
        currentCode.FailedAttempts != attempt ||
        currentCode.ExpiresAt <= DateTime.UtcNow)
    {
        return (false,
            "Verification request is no longer valid.");
    }

    if (!isValid)
    {
        int remaining =
            MaxFailedAttempts - currentCode.FailedAttempts;

        if (remaining <= 0)
        {
            currentCode.IsUsed = true;
        }

        await _context.SaveChangesAsync();
        await finalizeTransaction.CommitAsync();

        return (false,
            $"Incorrect or expired code. Remaining attempts: {remaining}.");
    }

    currentCode.IsUsed = true;
    currentUser.IsVerified = true;
    currentUser.UpdatedAt = DateTime.UtcNow;

    await _context.SaveChangesAsync();
    await finalizeTransaction.CommitAsync();

    return (true,
        "Account verified successfully.");
}


    // ==========================================
    // 3. HASH REGISTRATION OTP WITH HMAC-SHA256
    // ==========================================

    private string HashCode(int userId, string code)
    {
        string value =
            $"registration:{userId}:{code}";

        using var hmac =
            new HMACSHA256(_secretKey);

        byte[] hash = hmac.ComputeHash(
            Encoding.UTF8.GetBytes(value));

        return Convert.ToBase64String(hash);
    }
}