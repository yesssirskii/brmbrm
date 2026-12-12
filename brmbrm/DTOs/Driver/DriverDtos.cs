using System.ComponentModel.DataAnnotations;
using BrmBrm.Common;
using BrmBrm.Models;

namespace BrmBrm.DTOs;

/// <summary>The driver's own, full profile (includes their private base address).</summary>
public record DriverProfileDto(
    string? Bio,
    string? City,
    double? BaseLatitude,
    double? BaseLongitude,
    string? BaseAddress,
    int ServiceRadiusKm,
    string TimeZoneId,
    bool IsAcceptingRides,
    bool IsVerified,
    double RatingAverage,
    int RatingCount,
    int CompletedRides)
{
    public static DriverProfileDto From(DriverProfile p) => new(
        p.Bio, p.City, p.BaseLatitude, p.BaseLongitude, p.BaseAddress, p.ServiceRadiusKm, p.TimeZoneId,
        p.IsAcceptingRides, p.IsVerified, p.RatingAverage, p.RatingCount, p.CompletedRides);
}

/// <summary>Small driver card shown next to a car.</summary>
public record DriverSummaryDto(
    Guid Id,
    string DisplayName,
    string? AvatarUrl,
    string? City,
    bool IsVerified,
    double RatingAverage,
    int RatingCount,
    // How far the driver picks riders up (km), for the pickup map.
    int ServiceRadiusKm)
{
    public static DriverSummaryDto From(DriverProfile p) => new(
        p.UserId, UserNames.Display(p.User), p.User.AvatarUrl, p.City, p.IsVerified, p.RatingAverage, p.RatingCount, p.ServiceRadiusKm);
}

/// <summary>What a rider sees when opening a driver's profile.</summary>
public record PublicDriverProfileDto(
    DriverSummaryDto Driver,
    string? Bio,
    int CompletedRides,
    DateTimeOffset MemberSince,
    IReadOnlyList<CarSummaryDto> Cars,
    IReadOnlyList<ReviewDto> RecentReviews);

public record UpdateDriverProfileRequest(
    [MaxLength(2000)] string? Bio,
    [MaxLength(100)] string? City,
    [Range(-90, 90)] double? BaseLatitude,
    [Range(-180, 180)] double? BaseLongitude,
    [MaxLength(300)] string? BaseAddress,
    [Range(0, 500)] int ServiceRadiusKm,
    [Required, MaxLength(64)] string TimeZoneId,
    bool IsAcceptingRides);
