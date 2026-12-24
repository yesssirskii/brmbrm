using BrmBrm.Models.Enums;

namespace BrmBrm.Models;

public class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Always stored lower-case.</summary>
    public string Email { get; set; } = null!;
    /// <summary>"ivan.kovac", shown as @ivan.kovac. Always stored lower-case; see <see cref="Common.UserNames"/>.</summary>
    public string Username { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
    public string FirstName { get; set; } = null!;
    public string LastName { get; set; } = null!;
    public string? PhoneNumber { get; set; }
    public string? AvatarUrl { get; set; }
    public UserRole Role { get; set; }

    /// <summary>The app's language ("en" or "hr"), sent by the app. Notifications are written in it.</summary>
    public string Language { get; set; } = Common.Languages.English;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When they agreed to the Terms of Use and Privacy Policy. Null for accounts made before this was recorded.</summary>
    public DateTimeOffset? TermsAcceptedAt { get; set; }
    /// <summary>When they confirmed they're at least 18. Null for accounts made before this was recorded.</summary>
    public DateTimeOffset? AdultConfirmedAt { get; set; }

    /// <summary>
    /// Set when the user deleted their account. Their personal data is wiped at the same moment (see
    /// <see cref="Services.AccountService"/>); the row stays so past rides and payments still add up.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Set when an admin bans the user: they're logged out everywhere and can't log back in.</summary>
    public DateTimeOffset? BannedAt { get; set; }
    public string? BanReason { get; set; }

    public bool IsActive => DeletedAt is null && BannedAt is null;

    public RiderProfile? RiderProfile { get; set; }
    public DriverProfile? DriverProfile { get; set; }
    public List<RefreshToken> RefreshTokens { get; set; } = [];
}
