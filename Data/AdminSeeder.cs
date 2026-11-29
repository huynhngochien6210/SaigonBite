using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SaigonBite.Enums;
using SaigonBite.Models;

namespace SaigonBite.Data;

public static class AdminSeeder
{
    public static async Task SeedAsync(
        IServiceProvider services)
    {
        using var scope = services.CreateScope();

        var context = scope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();

        var configuration = scope.ServiceProvider
            .GetRequiredService<IConfiguration>();

        var passwordHasher = scope.ServiceProvider
            .GetRequiredService<IPasswordHasher<UserAccount>>();

        string? username =
            configuration["SeedAdmin:Username"];

        string? fullName =
            configuration["SeedAdmin:FullName"];

        string? password =
            configuration["SeedAdmin:Password"];

        bool resetPassword =
            configuration.GetValue<bool>(
                "SeedAdmin:ResetPassword");

        // Validate configuration
        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(fullName) ||
            string.IsNullOrWhiteSpace(password))
        {
            Console.WriteLine(
                "Admin credentials are not configured.");

            return;
        }

        if (password.Length < 12 ||
            password.Length > 128)
        {
            throw new InvalidOperationException(
                "Admin password must contain 12-128 characters.");
        }

        username = username.Trim();

        // Check existing account
        var existingUser = await context.UserAccounts
            .FirstOrDefaultAsync(u =>
                u.Username == username);

        // ==========================================
        // 1. EXISTING ADMIN ACCOUNT
        // ==========================================

        if (existingUser != null)
        {
            if (existingUser.Role != UserRole.Admin)
            {
                throw new InvalidOperationException(
                    "Admin username is already in use.");
            }

            if (!resetPassword)
            {
                Console.WriteLine(
                    "Admin account already exists.");

                return;
            }

            existingUser.PasswordHash =
                passwordHasher.HashPassword(
                    existingUser,
                    password);

            existingUser.UpdatedAt = DateTime.UtcNow;

            existingUser.SecurityStamp =
                Guid.NewGuid().ToString("N");

            await context.SaveChangesAsync();

            Console.WriteLine(
                "Admin password reset successfully.");

            return;
        }

        // ==========================================
        // 2. CREATE NEW ADMIN ACCOUNT
        // ==========================================

        var admin = new UserAccount
        {
            FullName = fullName.Trim(),
            Username = username,
            Role = UserRole.Admin,
            AccountType = null,
            IsVerified = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        admin.PasswordHash =
            passwordHasher.HashPassword(
                admin,
                password);

        context.UserAccounts.Add(admin);

        await context.SaveChangesAsync();

        Console.WriteLine(
            "Admin account created successfully.");
    }
}