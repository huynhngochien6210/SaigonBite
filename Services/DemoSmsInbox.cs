using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace SaigonBite.Services;

public sealed class DemoSmsInbox
{
    private readonly IMemoryCache _cache;
    private readonly IHttpContextAccessor _http;
    private readonly IConfiguration _config;
    private readonly ITimeLimitedDataProtector _protector;

    public DemoSmsInbox(
        IMemoryCache cache,
        IHttpContextAccessor http,
        IConfiguration config,
        IDataProtectionProvider protection)
    {
        _cache = cache;
        _http = http;
        _config = config;

        _protector = protection
            .CreateProtector("SaigonBite.DemoSms.Owner.v1")
            .ToTimeLimitedDataProtector();
    }

    public bool IsEnabled =>
        _config.GetValue<bool>("SmsOtp:SimulationEnabled") &&
        _config.GetValue<bool>("SmsOtp:DemoOnly");

    private HttpContext Context => _http.HttpContext!;

    // Grant demo ownership after successful registration
    public void Grant(int userId)
    {
        if (!IsEnabled)
            return;

        Context.Response.Cookies.Append(
            "SB.Demo." + userId,
            _protector.Protect(
                userId.ToString(),
                TimeSpan.FromDays(7)),
            new CookieOptions
            {
                HttpOnly = true,
                Secure = Context.Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                IsEssential = true,
                MaxAge = TimeSpan.FromDays(7),
                Path = "/"
            });
    }

    // Check demo account ownership
    public bool Owns(int userId)
    {
        if (!IsEnabled ||
            !Context.Request.Cookies.TryGetValue(
                "SB.Demo." + userId,
                out var value))
        {
            return false;
        }

        try
        {
            return _protector.Unprotect(value)
                == userId.ToString();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    public sealed record SmsMessage(
        int UserId,
        string PhoneNumber,
        string Code,
        string VerificationSid,
        DateTime ExpiresAt);

    private string Key =>
        "demo-sms:" + Context.Session.Id;

    // Store simulated SMS
    public void Store(
        int userId,
        string phone,
        string code,
        string sid,
        DateTime expiry)
    {
        if (!Owns(userId))
        {
            throw new InvalidOperationException(
                "Demo ownership required.");
        }

        var message = new SmsMessage(
            userId,
            phone,
            code,
            sid,
            expiry);

        _cache.Set(
            Key,
            message,
            new DateTimeOffset(expiry));
    }

    // Read SMS from current browser session
    public SmsMessage? Read()
    {
        if (!IsEnabled ||
            !_cache.TryGetValue<SmsMessage>(
                Key, out var message) ||
            message == null ||
            !Owns(message.UserId) ||
            message.ExpiresAt <= DateTime.UtcNow)
        {
            return null;
        }

        var session = Context.Session;

        if (session.GetInt32(
                "PendingVerificationUserId") != message.UserId &&
            session.GetInt32(
                "PasswordResetUserId") != message.UserId &&
            session.GetInt32(
                "ReactivationUserId") != message.UserId)
        {
            return null;
        }

        return message;
    }

    // Clear SMS after successful verification
    public void Clear(string sid)
    {
        if (_cache.TryGetValue<SmsMessage>(
                Key, out var message) &&
            message?.VerificationSid == sid)
        {
            _cache.Remove(Key);
        }
    }
}