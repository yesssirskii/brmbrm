using System.ComponentModel.DataAnnotations;
using BrmBrm.Models;
using BrmBrm.Models.Enums;

namespace BrmBrm.DTOs;

public record UserDto(
    Guid Id,
    string Email,
    string Username,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    UserRole Role,
    DateTimeOffset CreatedAt)
{
    public static UserDto From(User u) => new(u.Id, u.Email, u.Username, u.FirstName, u.LastName, u.PhoneNumber, u.AvatarUrl, u.Role, u.CreatedAt);
}

public record RiderProfileDto(DateOnly? DateOfBirth, double RatingAverage, int RatingCount, int CompletedRides)
{
    public static RiderProfileDto From(RiderProfile p) => new(p.DateOfBirth, p.RatingAverage, p.RatingCount, p.CompletedRides);
}

/// <summary>Everything the app needs right after login. Exactly one of the profiles is set, depending on the role.</summary>
public record MeResponse(UserDto User, RiderProfileDto? RiderProfile, DriverProfileDto? DriverProfile);

public record UpdateMeRequest(
    [Required, MaxLength(32)] string Username,
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    [MaxLength(32)] string? PhoneNumber);

/// <summary>The language the app is shown in; notifications are written in it.</summary>
public record UpdateLanguageRequest(
    [Required, RegularExpression("^(en|hr)$", ErrorMessage = "Language must be en or hr.")] string Language);

public record UpdateRiderProfileRequest(DateOnly? DateOfBirth);
