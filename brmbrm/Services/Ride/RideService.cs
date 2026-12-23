using System.Globalization;
using BrmBrm.Common;
using BrmBrm.Data;
using BrmBrm.DTOs;
using BrmBrm.Interfaces;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// The ride lifecycle:
/// <code>
/// AwaitingPayment ──paid──▶ Requested ──driver confirms──▶ Confirmed ──start──▶ InProgress ──complete──▶ Completed
///        │                     │  └──driver declines──▶ Declined           │
///        │                     └──no answer in time──▶ Expired             │
///        └──payment not finished──▶ Expired       (rider/driver cancels)──▶ Cancelled
/// </code>
/// Rides left behind once their booked time is over are closed automatically (see <c>CloseOverdueAsync</c>):
/// Confirmed but never started → Cancelled with a full refund; InProgress never completed → Completed.
///
/// </summary>
public class RideService(
    AppDbContext db,
    AvailabilityService availability,
    IPaymentProvider payments,
    NotificationService notifications,
    IRouteService routes,
    IOptions<RideOptions> rideOptions,
    IOptions<PayoutOptions> payoutOptions,
    IOptions<StripeOptions> stripeOptions,
    TimeProvider clock,
    ILogger<RideService> logger)
{
    private readonly RideOptions _options = rideOptions.Value;
    private readonly PayoutOptions _payouts = payoutOptions.Value;

    /// <summary>The price of a destination ride, before booking. Same calculation the booking itself uses.</summary>
    public async Task<RideQuoteDto> QuoteAsync(Guid riderId, RideQuoteRequest request, CancellationToken ct)
    {
        var car = await LoadBookableCarAsync(riderId, request.CarId, ct);
        var route = await ResolveDestinationRouteAsync(car, request.MeetingPointType,
            request.PickupLatitude, request.PickupLongitude, request.DestinationLatitude, request.DestinationLongitude, ct);
        return new RideQuoteDto(route.DistanceKm, route.TravelMinutes, route.DurationMinutes, car.PricePerKm!.Value,
            route.Price, car.Currency, _options.FreeCancellationHours);
    }

    private record DestinationRoute(decimal DistanceKm, int TravelMinutes, int DurationMinutes, decimal Price);

    /// <summary>
    /// Works out a destination ride: the pickup (the rider's pin, or the driver's base), the driving route
    /// from there to the destination, how long it blocks the driver, and the price. The price is always
    /// calculated here, never taken from the app.
    /// </summary>
    private async Task<DestinationRoute> ResolveDestinationRouteAsync(Car car, MeetingPointType meetingPointType,
        double? pickupLatitude, double? pickupLongitude, double destinationLatitude, double destinationLongitude, CancellationToken ct)
    {
        if (car.PricePerKm is not { } pricePerKm)
            throw ApiException.Conflict("This car isn't offered for destination rides.", "destination_not_offered");

        var driver = car.Driver;
        double fromLatitude, fromLongitude;
        switch (meetingPointType)
        {
            case MeetingPointType.DriverComesToRider:
                if (pickupLatitude is null || pickupLongitude is null)
                    throw ApiException.BadRequest("Send your pickup location.", "meeting_point_required");
                EnsureWithinServiceArea(driver, pickupLatitude.Value, pickupLongitude.Value);
                (fromLatitude, fromLongitude) = (pickupLatitude.Value, pickupLongitude.Value);
                break;
            case MeetingPointType.RiderComesToDriver:
                if (driver.BaseLatitude is null || driver.BaseLongitude is null)
                    throw ApiException.Conflict("This driver hasn't set a pickup location yet. Choose another meeting option.", "driver_has_no_location");
                (fromLatitude, fromLongitude) = (driver.BaseLatitude.Value, driver.BaseLongitude.Value);
                break;
            default:
                // The price depends on the pickup, so it can't be left open to change later.
                throw ApiException.BadRequest("Destination rides start at your pin or at the driver's place.", "invalid_meeting_point");
        }

        var route = await routes.GetDrivingRouteAsync(fromLatitude, fromLongitude, destinationLatitude, destinationLongitude, ct)
                    ?? throw ApiException.BadRequest("There's no driving route to that destination.", "no_route");
        var km = RidePricing.DistanceKm(route.DistanceMeters);
        if (km < 1)
            throw ApiException.BadRequest("The destination is too close to the pickup.", "destination_too_close");
        if (km > _options.MaxDestinationKm)
            throw ApiException.BadRequest($"Destination rides can be at most {_options.MaxDestinationKm} km.", "destination_too_far");

        var duration = RidePricing.RoundDuration(route.TravelSeconds, _options.StepMinutes);
        if (duration > _options.MaxDestinationDurationMinutes)
            throw ApiException.BadRequest($"Destination rides can take at most {_options.MaxDestinationDurationMinutes / 60} hours.", "destination_too_far");

        return new DestinationRoute(km, (int)Math.Ceiling(route.TravelSeconds / 60), duration, RidePricing.CalculateDistance(pricePerKm, km));
    }

    private async Task<Car> LoadBookableCarAsync(Guid riderId, Guid carId, CancellationToken ct)
    {
        var car = await db.Cars
            .Include(c => c.Driver).ThenInclude(d => d.User)
            .FirstOrDefaultAsync(c => c.Id == carId && c.DeletedAt == null, ct);
        if (car is null || !car.IsListed)
            throw ApiException.NotFound("Car");
        if (!car.Driver.IsAcceptingRides)
            throw ApiException.Conflict("This driver isn't accepting rides right now.", "driver_unavailable");
        if (car.DriverId == riderId)
            throw ApiException.BadRequest("You can't book your own car.", "own_car");
        if (await BlockService.AnyBetweenAsync(db, riderId, car.DriverId, ct))
            throw BlockService.Blocked("You can't book this driver.");
        return car;
    }

    public async Task<RideDto> CreateAsync(Guid riderId, CreateRideRequest request, CancellationToken ct)
    {
        ContentFilter.EnsureAllowed(request.Note);
        var car = await LoadBookableCarAsync(riderId, request.CarId, ct);

        var destination = request.Type == RideType.Destination;
        DestinationRoute? route = null;
        if (destination)
        {
            if (request.DestinationLatitude is null || request.DestinationLongitude is null)
                throw ApiException.BadRequest("Send the destination (destinationLatitude/destinationLongitude).", "destination_required");
            route = await ResolveDestinationRouteAsync(car, request.MeetingPointType, request.MeetingLatitude, request.MeetingLongitude,
                request.DestinationLatitude.Value, request.DestinationLongitude.Value, ct);
        }
        var durationMinutes = route?.DurationMinutes ?? request.DurationMinutes;

        var startsAt = request.StartsAt.ToUniversalTime();
        await availability.EnsureBookableAsync(car.Driver, startsAt, durationMinutes, ct, destination);

        var now = clock.GetUtcNow();
        var price = route?.Price ?? RidePricing.Calculate(car.PricePerHour, durationMinutes);
        var (platformFee, driverAmount) = RidePricing.Split(price, _payouts.CommissionPercent);
        var ride = new Ride
        {
            RiderId = riderId,
            DriverId = car.DriverId,
            CarId = car.Id,
            Car = car,
            Driver = car.Driver.User,
            Status = RideStatus.AwaitingPayment,
            Type = request.Type,
            StartsAt = startsAt,
            EndsAt = startsAt.AddMinutes(durationMinutes),
            DurationMinutes = durationMinutes,
            MeetingPointType = request.MeetingPointType,
            DestinationLatitude = destination ? request.DestinationLatitude : null,
            DestinationLongitude = destination ? request.DestinationLongitude : null,
            DestinationAddress = destination ? request.DestinationAddress?.Trim() : null,
            DistanceKm = route?.DistanceKm,
            PricePerKm = destination ? car.PricePerKm : null,
            RiderNote = request.Note?.Trim(),
            Price = price,
            Currency = car.Currency,
            Payment = new Payment
            {
                Provider = payments.Name,
                Amount = price,
                PlatformFeeAmount = platformFee,
                DriverAmount = driverAmount,
                Currency = car.Currency,
                Status = PaymentStatus.Pending,
            },
        };
        SetInitialMeetingPoint(ride, car.Driver, request);

        // Save first so the database's overlap constraint reserves the slot *before* we touch
        // the rider's money. If two riders race for the same slot, one of them gets a 409 here.
        db.Rides.Add(ride);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsExclusionViolation())
        {
            throw ApiException.Conflict("Someone just booked that time slot. Please pick another one.", "slot_unavailable");
        }

        var result = await payments.AuthorizeAsync(ride.Id, price, car.Currency, ct);
        ride.Payment.ProviderPaymentId = result.ProviderPaymentId;

        if (result.Authorized)
        {
            MarkPaymentAuthorized(ride, car.Driver.User, now);
        }
        else if (result.FailureReason is not null)
        {
            ride.Payment.Status = PaymentStatus.Failed;
            ride.Payment.FailureReason = result.FailureReason;
            ride.Status = RideStatus.Cancelled;
            ride.CancelledAt = now;
            ride.CancellationReason = "Payment failed.";
            await db.SaveChangesAsync(ct);
            throw new ApiException(StatusCodes.Status402PaymentRequired, $"Payment failed: {result.FailureReason}", "payment_failed");
        }
        // Otherwise the payment needs action in the app (e.g. Stripe PaymentSheet / 3-D Secure).
        // The ride stays AwaitingPayment until the provider's webhook reports success.

        await db.SaveChangesAsync(ct);
        await notifications.SendPushesAsync(ct);
        return await GetAsync(riderId, ride.Id, ct, result.ClientSecret);
    }

    /// <summary>
    /// What the app needs to show the payment sheet for a ride that's still waiting for payment:
    /// right after booking, or again if the rider closed the app before paying.
    /// </summary>
    public async Task<PaymentSheetDto> GetPaymentSheetAsync(Guid riderId, Guid rideId, CancellationToken ct)
    {
        var ride = await RidesWithDetails().AsNoTracking().FirstOrDefaultAsync(r => r.Id == rideId, ct);
        if (ride is null || ride.RiderId != riderId)
            throw ApiException.NotFound("Ride");
        EnsureStatus(ride, RideStatus.AwaitingPayment);

        var clientSecret = ride.Payment?.ProviderPaymentId is { } id ? await payments.GetClientSecretAsync(id, ct) : null;
        if (clientSecret is null)
            throw ApiException.Conflict("This ride doesn't need a payment from the app.", "no_payment_needed");

        var stripe = stripeOptions.Value;
        return new PaymentSheetDto(clientSecret, stripe.PublishableKey ?? "", stripe.MerchantDisplayName,
            stripe.ApplePayMerchantId, stripe.MerchantCountryCode, ride.Price, ride.Currency);
    }

    /// <summary>
    /// Called by the app after the payment sheet finishes: asks the provider whether the money is held
    /// and, if so, sends the request to the driver. The webhook does the same; whichever comes first wins.
    /// </summary>
    public async Task<RideDto> SyncPaymentAsync(Guid riderId, Guid rideId, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        if (ride.RiderId != riderId)
            throw ApiException.NotFound("Ride");
        await SyncPaymentAsync(ride, ct);
        return RideDto.From(ride, riderId, _options.FreeCancellationHours);
    }

    /// <summary>The webhook's way in: Stripe tells us something happened to a payment.</summary>
    public async Task SyncPaymentByProviderIdAsync(string providerPaymentId, CancellationToken ct)
    {
        var ride = await RidesWithDetails().FirstOrDefaultAsync(r => r.Payment!.ProviderPaymentId == providerPaymentId, ct);
        if (ride is null)
        {
            logger.LogWarning("Payment webhook for unknown payment {PaymentId}", providerPaymentId);
            return;
        }
        await SyncPaymentAsync(ride, ct);
    }

    private async Task SyncPaymentAsync(Ride ride, CancellationToken ct)
    {
        if (ride.Status != RideStatus.AwaitingPayment || ride.Payment is not { Status: PaymentStatus.Pending, ProviderPaymentId: { } id })
            return;

        var (state, lastError) = await payments.GetStateAsync(id, ct);
        var now = clock.GetUtcNow();
        switch (state)
        {
            case ProviderPaymentState.Authorized:
                MarkPaymentAuthorized(ride, ride.Driver, now);
                break;
            case ProviderPaymentState.Pending:
                // Still paying, or the card was declined and the rider can try another one.
                ride.Payment.FailureReason = lastError;
                break;
            default:
                // Captured or canceled outside the normal flow (e.g. in the Stripe dashboard): leave it for
                // the expiry job, which releases the slot.
                logger.LogWarning("Payment {PaymentId} for ride {RideId} is {State} while awaiting payment", id, ride.Id, state);
                return;
        }
        ride.Payment.UpdatedAt = now;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The webhook and the app checked at the same time; the other one already saved it.
            return;
        }
        await notifications.SendPushesAsync(ct);
    }

    public async Task<RideDto> ConfirmAsync(Guid driverId, Guid rideId, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        EnsureDriver(ride, driverId);
        EnsureStatus(ride, RideStatus.Requested);
        var now = clock.GetUtcNow();
        if (ride.RespondBy < now)
            throw ApiException.Conflict("This request has expired.", "request_expired");

        ride.Payment!.ChargeId = await payments.CaptureAsync(ride.Payment.ProviderPaymentId!, ct);
        ride.Payment.Status = PaymentStatus.Captured;
        ride.Payment.CapturedAt = now;

        ride.Status = RideStatus.Confirmed;
        ride.ConfirmedAt = now;
        if (ride.MeetingPointType == MeetingPointType.RiderComesToDriver)
        {
            // The driver's base is only revealed to the rider once the ride is confirmed.
            var driver = ride.Driver.DriverProfile!;
            ride.MeetingLatitude = driver.BaseLatitude;
            ride.MeetingLongitude = driver.BaseLongitude;
            ride.MeetingAddress = driver.BaseAddress;
        }

        var rideName = ride.Type == RideType.Destination
            ? $"destination ride{(ride.DestinationAddress is { } to ? $" to {to}" : "")}"
            : "ride";
        notifications.Add(ride.RiderId, NotificationType.RideConfirmed, "Ride confirmed! 🏁",
            $"{UserNames.Display(ride.Driver)} confirmed your {rideName} in the {CarName(ride.Car)} on {FormatStart(ride)}.", ride.Id);
        return await SaveAndReturnAsync(ride, driverId, ct);
    }

    public async Task<RideDto> DeclineAsync(Guid driverId, Guid rideId, string? reason, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        EnsureDriver(ride, driverId);
        EnsureStatus(ride, RideStatus.Requested);
        ContentFilter.EnsureAllowed(reason);
        var now = clock.GetUtcNow();

        await ReleasePaymentAsync(ride, now, ct);
        ride.Status = RideStatus.Declined;
        ride.DeclinedAt = now;
        ride.DeclineReason = reason?.Trim();

        notifications.Add(ride.RiderId, NotificationType.RideDeclined, "Ride declined",
            $"Your ride in the {CarName(ride.Car)} on {FormatStart(ride)} was declined. You haven't been charged.", ride.Id);
        return await SaveAndReturnAsync(ride, driverId, ct);
    }

    public async Task<RideDto> CancelAsync(Guid userId, Guid rideId, string? reason, CancellationToken ct)
    {
        ContentFilter.EnsureAllowed(reason);
        var ride = await LoadForUpdateAsync(rideId, ct);
        var now = clock.GetUtcNow();

        if (ride.RiderId == userId)
        {
            EnsureStatus(ride, RideStatus.AwaitingPayment, RideStatus.Requested, RideStatus.Confirmed);
            await CancelByRiderAsync(ride, now, fullRefund: false, ct);
        }
        else if (ride.DriverId == userId)
        {
            if (ride.Status == RideStatus.Requested)
                throw ApiException.BadRequest("Use decline for ride requests.", "use_decline");
            EnsureStatus(ride, RideStatus.Confirmed);
            await CancelByDriverAsync(ride, now, ct);
        }
        else
        {
            throw ApiException.NotFound("Ride");
        }

        MarkCancelled(ride, userId, reason?.Trim(), now);
        return await SaveAndReturnAsync(ride, userId, ct);
    }

    /// <summary>
    /// Ends every ride of the user that hasn't started yet, when their account is deleted or banned.
    /// The user's side is treated as the one cancelling: as a rider the normal refund rules apply
    /// (unless <paramref name="fullRefund"/>), and as a driver the rider always gets their money back.
    /// Rides in progress are left alone; callers decide what to do about those.
    /// </summary>
    public async Task CloseOpenRidesAsync(Guid userId, bool fullRefund, string reason, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var open = await RidesWithDetails()
            .Where(r => (r.RiderId == userId || r.DriverId == userId)
                        && (r.Status == RideStatus.AwaitingPayment || r.Status == RideStatus.Requested || r.Status == RideStatus.Confirmed))
            .ToListAsync(ct);

        foreach (var ride in open)
        {
            if (ride.RiderId == userId)
            {
                await CancelByRiderAsync(ride, now, fullRefund, ct);
                MarkCancelled(ride, userId, reason, now);
            }
            else if (ride.Status == RideStatus.Requested)
            {
                await ReleasePaymentAsync(ride, now, ct);
                ride.Status = RideStatus.Declined;
                ride.DeclinedAt = now;
                ride.DeclineReason = reason;
                notifications.Add(ride.RiderId, NotificationType.RideDeclined, "Ride declined",
                    $"Your ride in the {CarName(ride.Car)} on {FormatStart(ride)} can't go ahead. You haven't been charged.", ride.Id);
            }
            else
            {
                if (ride.Status == RideStatus.AwaitingPayment)
                    await ReleasePaymentAsync(ride, now, ct);
                else
                    await CancelByDriverAsync(ride, now, ct);
                MarkCancelled(ride, userId, reason, now);
            }
        }

        if (open.Count == 0)
            return;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ApiException.Conflict("One of your rides was just changed. Try again.", "ride_changed");
        }
        await notifications.SendPushesAsync(ct);
    }

    private async Task CancelByRiderAsync(Ride ride, DateTimeOffset now, bool fullRefund, CancellationToken ct)
    {
        if (ride.Status == RideStatus.Confirmed)
        {
            var hoursBeforeStart = (ride.StartsAt - now).TotalHours;
            if (fullRefund || hoursBeforeStart >= _options.FreeCancellationHours)
                await RefundAsync(ride.Payment!, ride.Payment!.Amount, now, ct);
            else
                // Late cancellation: no refund. The driver kept this time free, so they're paid as if
                // the ride had happened, once its booked time is over.
                ScheduleDriverPayout(ride, ride.EndsAt);
        }
        else
        {
            await ReleasePaymentAsync(ride, now, ct);
        }

        if (ride.Status != RideStatus.AwaitingPayment)
            notifications.Add(ride.DriverId, NotificationType.RideCancelled, "Ride cancelled",
                $"{UserNames.Display(ride.Rider)} cancelled the ride on {FormatStart(ride)}.", ride.Id);
    }

    /// <summary>Driver cancelling a confirmed ride always means a full refund for the rider.</summary>
    private async Task CancelByDriverAsync(Ride ride, DateTimeOffset now, CancellationToken ct)
    {
        await RefundAsync(ride.Payment!, ride.Payment!.Amount, now, ct);
        notifications.Add(ride.RiderId, NotificationType.RideCancelled, "Ride cancelled",
            $"{UserNames.Display(ride.Driver)} had to cancel your ride on {FormatStart(ride)}. You'll get a full refund.", ride.Id);
    }

    private static void MarkCancelled(Ride ride, Guid cancelledById, string? reason, DateTimeOffset now)
    {
        ride.Status = RideStatus.Cancelled;
        ride.CancelledAt = now;
        ride.CancelledById = cancelledById;
        ride.CancellationReason = reason;
    }

    public async Task<RideDto> UpdateMeetingPointAsync(Guid userId, Guid rideId, UpdateMeetingPointRequest request, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        if (ride.RiderId != userId && ride.DriverId != userId)
            throw ApiException.NotFound("Ride");
        EnsureStatus(ride, RideStatus.AwaitingPayment, RideStatus.Requested, RideStatus.Confirmed);
        if (ride.Type == RideType.Destination)
            throw ApiException.BadRequest("The pickup of a destination ride is part of its price and can't be changed. Cancel and book again instead.", "meeting_point_fixed");

        switch (ride.MeetingPointType)
        {
            case MeetingPointType.RiderComesToDriver:
                throw ApiException.BadRequest("The meeting point is the driver's location for this ride.", "meeting_point_fixed");
            case MeetingPointType.DriverComesToRider:
                if (ride.RiderId != userId)
                    throw ApiException.Forbidden("Only the rider can change the pickup location.");
                EnsureWithinServiceArea(ride.Driver.DriverProfile!, request.Latitude, request.Longitude);
                break;
        }

        ride.MeetingLatitude = request.Latitude;
        ride.MeetingLongitude = request.Longitude;
        ride.MeetingAddress = request.Address?.Trim();

        var otherUserId = ride.RiderId == userId ? ride.DriverId : ride.RiderId;
        var who = ride.RiderId == userId ? ride.Rider : ride.Driver;
        notifications.Add(otherUserId, NotificationType.MeetingPointUpdated, "Meeting point updated",
            $"{UserNames.Display(who)} changed the meeting point to {request.Address ?? "a new location"}.", ride.Id);
        return await SaveAndReturnAsync(ride, userId, ct);
    }

    public async Task<RideDto> StartAsync(Guid driverId, Guid rideId, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        EnsureDriver(ride, driverId);
        EnsureStatus(ride, RideStatus.Confirmed);
        var now = clock.GetUtcNow();
        if (now < ride.StartsAt.AddMinutes(-30))
            throw ApiException.BadRequest("A ride can be started at most 30 minutes early.", "too_early");
        // Once the booked time is over the ride is closed and the rider refunded (see CloseOverdueAsync).
        if (now >= ride.EndsAt)
            throw ApiException.Conflict("The time booked for this ride is over.", "ride_time_over");

        ride.Status = RideStatus.InProgress;
        ride.StartedAt = now;
        notifications.Add(ride.RiderId, NotificationType.RideStarted, "Your ride has started 🏎️", $"Enjoy the {CarName(ride.Car)}!", ride.Id);
        return await SaveAndReturnAsync(ride, driverId, ct);
    }

    public async Task<RideDto> CompleteAsync(Guid driverId, Guid rideId, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        EnsureDriver(ride, driverId);
        EnsureStatus(ride, RideStatus.InProgress);

        MarkCompleted(ride, clock.GetUtcNow());
        return await SaveAndReturnAsync(ride, driverId, ct);
    }

    private void MarkCompleted(Ride ride, DateTimeOffset now)
    {
        ride.Status = RideStatus.Completed;
        ride.CompletedAt = now;
        ScheduleDriverPayout(ride, now);
        ride.Driver.DriverProfile!.CompletedRides++;
        if (ride.Rider.RiderProfile is not null)
            ride.Rider.RiderProfile.CompletedRides++;

        notifications.Add(ride.RiderId, NotificationType.RideCompleted, "How was your ride?",
            $"Rate your ride with {UserNames.Display(ride.Driver)} in the {CarName(ride.Car)}.", ride.Id);
    }

    public async Task<ReviewDto> AddReviewAsync(Guid userId, Guid rideId, CreateReviewRequest request, CancellationToken ct)
    {
        var ride = await LoadForUpdateAsync(rideId, ct);
        if (ride.RiderId != userId && ride.DriverId != userId)
            throw ApiException.NotFound("Ride");
        EnsureStatus(ride, RideStatus.Completed);
        if (ride.Reviews.Any(r => r.AuthorId == userId))
            throw ApiException.Conflict("You already reviewed this ride.", "already_reviewed");
        ContentFilter.EnsureAllowed(request.Comment);

        var isRider = ride.RiderId == userId;
        var review = new Review
        {
            RideId = ride.Id,
            AuthorId = userId,
            Author = isRider ? ride.Rider : ride.Driver,
            SubjectId = isRider ? ride.DriverId : ride.RiderId,
            Rating = request.Rating,
            Comment = request.Comment?.Trim(),
        };
        db.Reviews.Add(review);

        if (isRider)
        {
            var profile = ride.Driver.DriverProfile!;
            (profile.RatingAverage, profile.RatingCount) = AddRating(profile.RatingAverage, profile.RatingCount, request.Rating);
        }
        else if (ride.Rider.RiderProfile is { } profile)
        {
            (profile.RatingAverage, profile.RatingCount) = AddRating(profile.RatingAverage, profile.RatingCount, request.Rating);
        }

        notifications.Add(review.SubjectId, NotificationType.NewReview, "You got a new review",
            $"{UserNames.Display(review.Author)} gave you {request.Rating}★.", ride.Id);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            throw ApiException.Conflict("You already reviewed this ride.", "already_reviewed");
        }
        await notifications.SendPushesAsync(ct);
        return ReviewDto.From(review);
    }

    public async Task<RideDto> GetAsync(Guid userId, Guid rideId, CancellationToken ct, string? clientSecret = null)
    {
        var ride = await RidesWithDetails().AsNoTracking().FirstOrDefaultAsync(r => r.Id == rideId, ct);
        if (ride is null || (ride.RiderId != userId && ride.DriverId != userId))
            throw ApiException.NotFound("Ride");
        return RideDto.From(ride, userId, _options.FreeCancellationHours, clientSecret);
    }

    public async Task<PagedResult<RideDto>> ListAsync(Guid userId, UserRole role, RideListView view, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var query = RidesWithDetails().AsNoTracking();
        query = role == UserRole.JoyDriver ? query.Where(r => r.DriverId == userId) : query.Where(r => r.RiderId == userId);
        query = FilterByView(query, view);

        var total = await query.CountAsync(ct);
        var rides = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<RideDto>(rides.Select(r => RideDto.From(r, userId, _options.FreeCancellationHours)).ToList(), page, pageSize, total);
    }

    /// <summary>
    /// Every ride on the platform, whoever booked or drives it. Only for admins (the controller checks).
    /// With a view, it's filtered and sorted the same way as My rides; without one, it's all of them,
    /// latest start first (what build 5 of the app asks for).
    /// </summary>
    public async Task<PagedResult<RideDto>> ListAllAsync(Guid viewerId, RideListView? view, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = RidesWithDetails().AsNoTracking();
        query = view is { } v ? FilterByView(query, v) : query.OrderByDescending(r => r.StartsAt);
        var total = await query.CountAsync(ct);
        var rides = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<RideDto>(rides.Select(r => RideDto.From(r, viewerId, _options.FreeCancellationHours)).ToList(), page, pageSize, total);
    }

    /// <summary>The filter and sort order behind each My rides view, shared with the admin's All rides.</summary>
    private IQueryable<Ride> FilterByView(IQueryable<Ride> query, RideListView view)
    {
        var timedOutSince = clock.GetUtcNow().AddDays(-_options.TimedOutVisibleDays);
        return view switch
        {
            // Only CloseOverdueAsync cancels without a CancelledById.
            RideListView.TimedOut => query
                .Where(r => r.Status == RideStatus.Cancelled && r.CancelledById == null && r.StartedAt == null
                            && r.CancelledAt >= timedOutSince)
                .OrderByDescending(r => r.CancelledAt),
            RideListView.Upcoming => query.Where(r => Ride.BlockingStatuses.Contains(r.Status)).OrderBy(r => r.StartsAt),
            RideListView.Past => query.Where(r => Ride.FinishedStatuses.Contains(r.Status)).OrderByDescending(r => r.StartsAt),
            RideListView.Requests => query.Where(r => r.Status == RideStatus.Requested).OrderBy(r => r.RespondBy),
            _ => throw ApiException.BadRequest("Unknown view.", "invalid_view"),
        };
    }

    /// <summary>
    /// Called every minute by <see cref="RideExpiryWorker"/>: releases slots whose payment was never
    /// finished, expires requests the driver didn't answer in time, and reminds drivers about requests
    /// that are about to expire.
    /// </summary>
    public async Task<int> ExpireStaleAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var paymentCutoff = now.AddMinutes(-_options.PaymentWindowMinutes);

        var stale = await db.Rides
            .Include(r => r.Payment)
            .Include(r => r.Car)
            .Include(r => r.Driver).ThenInclude(u => u.DriverProfile)
            .Where(r => (r.Status == RideStatus.AwaitingPayment && r.CreatedAt < paymentCutoff)
                        || (r.Status == RideStatus.Requested && r.RespondBy < now))
            .OrderBy(r => r.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        foreach (var ride in stale)
        {
            try
            {
                var wasRequested = ride.Status == RideStatus.Requested;
                await ReleasePaymentAsync(ride, now, ct);
                ride.Status = RideStatus.Expired;

                if (wasRequested)
                {
                    notifications.Add(ride.RiderId, NotificationType.RideExpired, "Ride request expired",
                        $"The driver didn't respond in time for the {CarName(ride.Car)} on {FormatStart(ride)}. You haven't been charged.", ride.Id);
                    notifications.Add(ride.DriverId, NotificationType.RideExpired, "Ride request expired",
                        $"You missed a ride request for the {CarName(ride.Car)} on {FormatStart(ride)}.", ride.Id);
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to expire ride {RideId}", ride.Id);
                db.ChangeTracker.Clear();
            }
        }

        var overdue = await CloseOverdueAsync(now, ct);
        await RemindDriversAsync(now, ct);

        await notifications.SendPushesAsync(ct);
        return stale.Count + overdue;
    }

    /// <summary>
    /// Closes rides whose booked time has passed without the driver moving them on:
    /// <list type="bullet">
    /// <item>Confirmed but never started by the booked end → cancelled with a full refund, like a driver no-show.
    /// <c>CancelledById</c> stays empty, which tells the app the system closed it.</item>
    /// <item>Started but never marked complete → completed <see cref="RideOptions.AutoCompleteAfterMinutes"/> after the booked end.</item>
    /// </list>
    /// </summary>
    private async Task<int> CloseOverdueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var completeBefore = now.AddMinutes(-_options.AutoCompleteAfterMinutes);
        var overdue = await RidesWithDetails()
            .Where(r => (r.Status == RideStatus.Confirmed && r.EndsAt <= now)
                        || (r.Status == RideStatus.InProgress && r.EndsAt <= completeBefore))
            .OrderBy(r => r.EndsAt)
            .Take(100)
            .ToListAsync(ct);

        foreach (var ride in overdue)
        {
            try
            {
                if (ride.Status == RideStatus.Confirmed)
                {
                    await RefundAsync(ride.Payment!, ride.Payment!.Amount, now, ct);
                    ride.Status = RideStatus.Cancelled;
                    ride.CancelledAt = now;
                    ride.CancellationReason = "Not started before the booked time ended.";
                    notifications.Add(ride.RiderId, NotificationType.RideCancelled, "Ride didn't happen",
                        $"Your ride in the {CarName(ride.Car)} on {FormatStart(ride)} was never started. You'll get a full refund.", ride.Id);
                    notifications.Add(ride.DriverId, NotificationType.RideCancelled, "Ride closed",
                        $"You didn't start the ride on {FormatStart(ride)}, so it was closed and {UserNames.Display(ride.Rider)} got a full refund.", ride.Id);
                }
                else
                {
                    MarkCompleted(ride, now);
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to close overdue ride {RideId}", ride.Id);
                db.ChangeTracker.Clear();
            }
        }

        return overdue.Count;
    }

    /// <summary>Nudges drivers whose requests are about to expire. Each ride gets one reminder.</summary>
    private async Task RemindDriversAsync(DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.Rides
            .Include(r => r.Car)
            .Include(r => r.Driver).ThenInclude(u => u.DriverProfile)
            .Where(r => r.Status == RideStatus.Requested && r.RemindDriverAt <= now && r.RespondBy > now)
            .OrderBy(r => r.RespondBy)
            .Take(100)
            .ToListAsync(ct);

        foreach (var ride in due)
        {
            ride.RemindDriverAt = null;
            notifications.Add(ride.DriverId, NotificationType.RideRequestReminder, "Ride request waiting ⏳",
                $"You still haven't answered the request for the {CarName(ride.Car)} on {FormatStart(ride)}. " +
                $"It expires at {FormatLocal(ride, ride.RespondBy!.Value)}.", ride.Id);
        }

        if (due.Count > 0)
            await db.SaveChangesAsync(ct);
    }

    // ---- helpers ----

    private void SetInitialMeetingPoint(Ride ride, DriverProfile driver, CreateRideRequest request)
    {
        switch (request.MeetingPointType)
        {
            case MeetingPointType.DriverComesToRider:
                if (request.MeetingLatitude is null || request.MeetingLongitude is null)
                    throw ApiException.BadRequest("Send your pickup location (meetingLatitude/meetingLongitude).", "meeting_point_required");
                EnsureWithinServiceArea(driver, request.MeetingLatitude.Value, request.MeetingLongitude.Value);
                ride.MeetingLatitude = request.MeetingLatitude;
                ride.MeetingLongitude = request.MeetingLongitude;
                ride.MeetingAddress = request.MeetingAddress?.Trim();
                break;

            case MeetingPointType.RiderComesToDriver:
                if (driver.BaseLatitude is null)
                    throw ApiException.Conflict("This driver hasn't set a pickup location yet. Choose another meeting option.", "driver_has_no_location");
                // Filled in from the driver's base when the ride is confirmed.
                break;

            case MeetingPointType.AgreedLocation:
                // Optional suggestion now; either side can change it later.
                if (request.MeetingLatitude is null != request.MeetingLongitude is null)
                    throw ApiException.BadRequest("Send both meetingLatitude and meetingLongitude, or neither.", "invalid_location");
                ride.MeetingLatitude = request.MeetingLatitude;
                ride.MeetingLongitude = request.MeetingLongitude;
                ride.MeetingAddress = request.MeetingAddress?.Trim();
                break;
        }
    }

    private static void EnsureWithinServiceArea(DriverProfile driver, double latitude, double longitude)
    {
        if (driver.BaseLatitude is null || driver.BaseLongitude is null)
            throw ApiException.Conflict("This driver doesn't offer pickups yet. Choose another meeting option.", "driver_has_no_location");
        var distance = Geo.DistanceKm(driver.BaseLatitude.Value, driver.BaseLongitude.Value, latitude, longitude);
        if (distance > driver.ServiceRadiusKm)
            throw ApiException.BadRequest(
                $"That's {distance:0.#} km from the driver, who only picks up within {driver.ServiceRadiusKm} km.", "outside_service_area");
    }

    private void MarkPaymentAuthorized(Ride ride, User driver, DateTimeOffset now)
    {
        ride.Payment!.Status = PaymentStatus.Authorized;
        ride.Payment.AuthorizedAt = now;
        ride.Status = RideStatus.Requested;

        var respondBy = now.AddHours(_options.DriverResponseHours);
        var latest = ride.StartsAt.AddHours(-1);
        ride.RespondBy = respondBy < latest ? respondBy : latest;

        // An hour before the deadline, or halfway through if the driver has less than two hours.
        var window = ride.RespondBy.Value - now;
        var remindBefore = TimeSpan.FromMinutes(_options.DriverReminderMinutes);
        if (window / 2 < remindBefore) remindBefore = window / 2;
        ride.RemindDriverAt = window >= TimeSpan.FromMinutes(30) ? ride.RespondBy - remindBefore : null;

        var what = ride.Type == RideType.Destination
            ? $"a destination ride ({ride.DistanceKm?.ToString("0.#", CultureInfo.InvariantCulture)} km{(ride.DestinationAddress is { } to ? $" to {to}" : "")}) on {FormatStart(ride)}"
            : $"a ride on {FormatStart(ride)} for {ride.DurationMinutes} min";
        notifications.Add(driver.Id, NotificationType.RideRequested, "New ride request 🔑",
            $"Someone wants {what}. Respond by {FormatLocal(ride, ride.RespondBy.Value)}.", ride.Id);
    }

    /// <summary>
    /// Sets when the driver's share is sent (see <see cref="PayoutService.ProcessDueTransfersAsync"/>):
    /// <see cref="PayoutOptions.TransferDelayMinutes"/> after <paramref name="from"/>. Only for captured, unrefunded payments.
    /// </summary>
    private void ScheduleDriverPayout(Ride ride, DateTimeOffset from)
    {
        if (ride.Payment is not { Status: PaymentStatus.Captured, TransferId: null } payment || payment.DriverAmount <= 0)
            return;
        payment.TransferDueAt = from.AddMinutes(_payouts.TransferDelayMinutes);
    }

    /// <summary>Releases the hold on the rider's card for a ride that never got confirmed.</summary>
    private async Task ReleasePaymentAsync(Ride ride, DateTimeOffset now, CancellationToken ct)
    {
        var payment = ride.Payment;
        if (payment?.ProviderPaymentId is null || payment.Status is not (PaymentStatus.Pending or PaymentStatus.Authorized))
            return;
        await payments.VoidAsync(payment.ProviderPaymentId, ct);
        payment.Status = PaymentStatus.Voided;
        payment.UpdatedAt = now;
    }

    private async Task RefundAsync(Payment payment, decimal amount, DateTimeOffset now, CancellationToken ct)
    {
        if (payment.ProviderPaymentId is null || payment.Status != PaymentStatus.Captured || amount <= 0)
            return;
        await payments.RefundAsync(payment.ProviderPaymentId, amount, ct);
        payment.RefundedAmount += amount;
        payment.Status = payment.RefundedAmount >= payment.Amount ? PaymentStatus.Refunded : PaymentStatus.PartiallyRefunded;
        payment.RefundedAt = now;
    }

    private static (double Average, int Count) AddRating(double average, int count, int rating) =>
        (Math.Round((average * count + rating) / (count + 1), 2), count + 1);

    private IQueryable<Ride> RidesWithDetails() =>
        db.Rides
            .Include(r => r.Car).ThenInclude(c => c.Photos)
            .Include(r => r.Rider).ThenInclude(u => u.RiderProfile)
            .Include(r => r.Driver).ThenInclude(u => u.DriverProfile)
            .Include(r => r.Payment)
            .Include(r => r.Reviews)
            .AsSplitQuery();

    private async Task<Ride> LoadForUpdateAsync(Guid rideId, CancellationToken ct) =>
        await RidesWithDetails().FirstOrDefaultAsync(r => r.Id == rideId, ct) ?? throw ApiException.NotFound("Ride");

    private async Task<RideDto> SaveAndReturnAsync(Ride ride, Guid viewerId, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ApiException.Conflict("This ride was just changed by someone else. Refresh and try again.", "ride_changed");
        }
        await notifications.SendPushesAsync(ct);
        return RideDto.From(ride, viewerId, _options.FreeCancellationHours);
    }

    private static void EnsureDriver(Ride ride, Guid driverId)
    {
        if (ride.DriverId != driverId)
            throw ApiException.NotFound("Ride");
    }

    private static void EnsureStatus(Ride ride, params RideStatus[] allowed)
    {
        if (!allowed.Contains(ride.Status))
            throw ApiException.Conflict($"Not possible while the ride is {ride.Status}.", "invalid_ride_status");
    }

    private static string CarName(Car car) => $"{car.Make} {car.Model}";

    private static string FormatStart(Ride ride) => FormatLocal(ride, ride.StartsAt);

    /// <summary>Formats a time in the driver's time zone, since that's where the ride happens.</summary>
    internal static string FormatLocal(Ride ride, DateTimeOffset time)
    {
        var timeZoneId = ride.Driver?.DriverProfile?.TimeZoneId ?? ride.Car?.Driver?.TimeZoneId;
        var local = timeZoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var tz)
            ? TimeZoneInfo.ConvertTime(time, tz)
            : time;
        return local.ToString("ddd d MMM 'at' HH:mm", CultureInfo.InvariantCulture);
    }
}
