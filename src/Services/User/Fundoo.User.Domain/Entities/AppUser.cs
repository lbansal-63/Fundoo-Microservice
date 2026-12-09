namespace Fundoo.User.Domain.Entities;

public static class UserRoles
{
    public const string User = "User";
    public const string Admin = "Admin";

    public static bool IsValid(string? role) =>
        string.Equals(role, User, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string role) =>
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase) ? Admin : User;
}

public class AppUser
{
    public Guid Id { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = UserRoles.User;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public string? GoogleSubject { get; set; }

    // 2FA (TOTP)
    public bool TwoFactorEnabled { get; set; }
    public string? TwoFactorSecret { get; set; }          // AES-GCM encrypted
    public long TwoFactorLastStep { get; set; }           // replay protection
    public string? RecoveryCodeHashes { get; set; }       // JSON array of hashes
    public int TwoFactorFailedCount { get; set; }
    public DateTime? TwoFactorLockedUntilUtc { get; set; }
}