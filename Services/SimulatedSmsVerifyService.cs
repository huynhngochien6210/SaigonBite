using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;
using SaigonBite.Data;
using SaigonBite.Enums;

namespace SaigonBite.Services;

public class SimulatedSmsVerifyService
    : ITwilioVerifyService
{
    private readonly IMemoryCache _cache;
    private readonly DemoSmsInbox _inbox;
    private readonly ApplicationDbContext _db;
    private readonly IHttpContextAccessor _http;

    private sealed record Challenge(
        int UserId,
        string Phone,
        string Code,
        string SessionId,
        DateTime Expiry)
    {
        public int Attempts;
        public bool Used;
    }

    public SimulatedSmsVerifyService(
        IMemoryCache cache,
        DemoSmsInbox inbox,
        ApplicationDbContext db,
        IHttpContextAccessor http)
    {
        _cache = cache;
        _inbox = inbox;
        _db = db;
        _http = http;
    }

    public bool IsAvailable => _inbox.IsEnabled;

    private string SessionId =>
        _http.HttpContext!.Session.Id;

    // Generate simulated SMS OTP
    public async Task<string> SendCodeAsync(
        string phoneNumber)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException(
                "SMS simulation is disabled.");
        }

        string phone = phoneNumber.Trim();

        if (!Regex.IsMatch(
                phone, @"\A0[35789][0-9]{8}\z"))
        {
            throw new InvalidOperationException(
                "Invalid phone number.");
        }

        int userId = await _db.UserAccounts
            .AsNoTracking()
            .Where(u =>
                u.Role == UserRole.Customer &&
                u.AccountType == AccountType.LocalCustomer &&
                u.LocalCustomer != null &&
                u.LocalCustomer.PhoneNumber == phone)
            .Select(u => u.UserId)
            .SingleOrDefaultAsync();

        bool ownsAccount =
    userId > 0 && _inbox.Owns(userId);

Console.WriteLine(
    $"[SMS DEMO] Account found: {userId > 0}");

Console.WriteLine(
    $"[SMS DEMO] Ownership valid: {ownsAccount}");

if (!ownsAccount)
{
    throw new InvalidOperationException(
        "Demo account ownership required.");
}

        string code = RandomNumberGenerator
            .GetInt32(0, 1000000)
            .ToString("D6");

        string sid =
            "SM" + Guid.NewGuid().ToString("N");

        DateTime expiry =
            DateTime.UtcNow.AddMinutes(5);

        var challenge = new Challenge(
            userId,
            phone,
            code,
            SessionId,
            expiry);

        _cache.Set(
            sid,
            challenge,
            new DateTimeOffset(expiry));

        _inbox.Store(
            userId,
            phone,
            code,
            sid,
            expiry);

        Console.WriteLine(
    "[SMS DEMO] OTP generated and stored successfully.");

        return sid;
    }

    // Verify simulated SMS OTP
    public Task<bool> VerifyCodeAsync(
        string phoneNumber,
        string verificationSid,
        string code)
    {
        if (!IsAvailable ||
            !_cache.TryGetValue<Challenge>(
                verificationSid, out var challenge) ||
            challenge == null ||
            !_inbox.Owns(challenge.UserId) ||
            challenge.SessionId != SessionId ||
            challenge.Phone != phoneNumber.Trim())
        {
            return Task.FromResult(false);
        }

        if (string.IsNullOrEmpty(code) ||
            !Regex.IsMatch(code, @"\A[0-9]{6}\z"))
        {
            return Task.FromResult(false);
        }

        lock (challenge)
        {
            if (challenge.Used ||
                challenge.Attempts >= 5 ||
                challenge.Expiry <= DateTime.UtcNow)
            {
                return Task.FromResult(false);
            }

            challenge.Attempts++;

            bool valid =
                CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(challenge.Code),
                    Encoding.UTF8.GetBytes(code));

            if (valid || challenge.Attempts >= 5)
            {
                challenge.Used = true;

                _cache.Remove(verificationSid);

                _inbox.Clear(verificationSid);
            }

            return Task.FromResult(valid);
        }
    }
}