using System.Security.Claims;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

using SaigonBite.Data;
using SaigonBite.Repositories;
using SaigonBite.Models;
using SaigonBite.Services;
using SaigonBite.Enums;
using SaigonBite.Security;

var builder = WebApplication.CreateBuilder(args);
var isRender =
    builder.Configuration["RENDER"] == "true";
// ==========================================
// 1. MVC
// ==========================================

builder.Services.AddControllersWithViews();
if (isRender)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedProto;

        options.ForwardLimit = 1;

        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
}
// ==========================================
// 2. DATABASE
// ==========================================

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString(
            "DefaultConnection")));

// ==========================================
// 3. DEPENDENCY INJECTION
// ==========================================

// UC-D: Order

builder.Services.AddScoped<
    IOrderRepository,
    OrderRepository>();

builder.Services.AddScoped<PricingService>();

builder.Services.AddScoped<OrderService>();

builder.Services.AddScoped<
    IOrderHistoryService,
    OrderHistoryService>();

// UC-D & UC-E Integration

builder.Services.AddScoped<
    ICustomerAccountService,
    CustomerAccountService>();

// ==========================================
// UC-E: OTP Delivery
// ==========================================

builder.Services.AddScoped<ConsoleOtpDeliveryService>();

builder.Services.AddScoped<GmailOtpDeliveryService>();

builder.Services.AddScoped<GmailApiOtpDeliveryService>();

builder.Services.AddScoped<
    IOtpDeliveryService,
    OtpDeliveryService>();

// ==========================================
// UC-E: SMS OTP Provider
// ==========================================

builder.Services.AddMemoryCache();

builder.Services.AddHttpContextAccessor();

if (isRender)
{
    builder.Services.AddDataProtection()
        .PersistKeysToDbContext<ApplicationDbContext>()
        .SetApplicationName("SaigonBite.Render");
}
else
{
    var keysPath = Path.Combine(
        builder.Environment.ContentRootPath,
        "App_Data",
        "DataProtectionKeys");

    Directory.CreateDirectory(keysPath);

    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath))
        .SetApplicationName("SaigonBite");
}

builder.Services.AddScoped<DemoSmsInbox>();

if (builder.Configuration.GetValue<bool>(
        "SmsOtp:SimulationEnabled") &&
    builder.Configuration.GetValue<bool>(
        "SmsOtp:DemoOnly"))
{
    builder.Services.AddScoped<
        ITwilioVerifyService,
        SimulatedSmsVerifyService>();
}
else
{
    builder.Services.AddScoped<
        ITwilioVerifyService,
        TwilioVerifyService>();
}

builder.Services.AddScoped<SmsOtpGuard>();

// ==========================================
// UC-E: Account Management
// ==========================================

builder.Services.AddScoped<
    IAccountService,
    AccountService>();

builder.Services.AddScoped<
    IVerificationService,
    VerificationService>();

builder.Services.AddScoped<
    IPasswordResetService,
    PasswordResetService>();

builder.Services.AddScoped<
    IAccountReactivationService,
    AccountReactivationService>();

builder.Services.AddScoped<
    SaigonBite.Services.IAuthenticationService,
    SaigonBite.Services.AuthenticationService>();

builder.Services.AddScoped<
    IPasswordHasher<UserAccount>,
    PasswordHasher<UserAccount>>();

// ==========================================
// 4. SESSION
// ==========================================

builder.Services.AddDistributedMemoryCache();

builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);

    options.Cookie.HttpOnly = true;

    options.Cookie.IsEssential = true;

    options.Cookie.SameSite = SameSiteMode.Lax;

    options.Cookie.SecurePolicy =
        builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
});

// ==========================================
// 5. AUTHENTICATION
// ==========================================

builder.Services
    .AddAuthentication(
        CookieAuthenticationDefaults.AuthenticationScheme)

    .AddCookie(options =>
    {
        options.Cookie.Name = "SaigonBite.Auth";

        options.LoginPath = "/Account/Login";

        options.AccessDeniedPath = "/Account/Login";

        options.Cookie.HttpOnly = true;

        options.Cookie.SameSite = SameSiteMode.Lax;

        options.Cookie.SecurePolicy =
            builder.Environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;

        options.ExpireTimeSpan = TimeSpan.FromHours(8);

        options.SlidingExpiration = true;

        // Validate customer account on each request

        options.Events.OnValidatePrincipal = async context =>
        {
            var principal = context.Principal;

            if (principal == null)
                return;

            if (!principal.IsInRole("Customer"))
                return;

            var userIdValue = principal.FindFirstValue(
                ClaimTypes.NameIdentifier);

            var securityStamp = principal.FindFirstValue(
                AuthClaimTypes.SecurityStamp);

            if (!int.TryParse(userIdValue, out int userId) ||
                userId <= 0 ||
                string.IsNullOrWhiteSpace(securityStamp))
            {
                context.RejectPrincipal();

                await context.HttpContext.SignOutAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme);

                context.HttpContext.Session.Clear();

                return;
            }

            var db = context.HttpContext.RequestServices
                .GetRequiredService<ApplicationDbContext>();

            var user = await db.UserAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(u =>
                    u.UserId == userId);

            if (user == null ||
                user.Role != UserRole.Customer ||
                !user.IsActive ||
                !user.IsVerified ||
                user.SecurityStamp != securityStamp)
            {
                
                context.RejectPrincipal();

                await context.HttpContext.SignOutAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme);

                context.HttpContext.Session.Clear();
            }
        };
    });

// ==========================================
// 6. AUTHORIZATION
// ==========================================

builder.Services.AddAuthorization();

var app = builder.Build();

// ==========================================
// 7. ADMIN SEEDER
// ==========================================

if (app.Environment.IsDevelopment() &&
    args.Contains("--seed-admin"))
{
    await AdminSeeder.SeedAsync(app.Services);

    return;
}

// ==========================================
// 8. HTTP REQUEST PIPELINE
// ==========================================

// ==========================================
// 8. HTTP REQUEST PIPELINE
// ==========================================

if (isRender)
{
    app.UseForwardedHeaders();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");

    app.UseHsts();
}

if (!isRender)
{
    app.UseHttpsRedirection();
}

app.UseStaticFiles();

app.UseRouting();

app.UseSession();

app.UseAuthentication();

app.UseAuthorization();

// ==========================================
// 9. ROUTING
// ==========================================

app.MapGet("/", (HttpContext context) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        if (context.User.IsInRole("Admin"))
        {
            return Results.Redirect("/Admin/Dashboard");
        }

        if (context.User.IsInRole("Customer"))
        {
            return Results.Redirect("/Home/Index");
        }
    }

    return Results.Redirect("/Home/Portal");
}).AllowAnonymous();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// ==========================================
// 10. RUN APPLICATION
// ==========================================

app.Run();