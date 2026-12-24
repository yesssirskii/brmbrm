using Microsoft.AspNetCore.RateLimiting;
using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BrmBrm.Controllers;

[Route("api/rides")]
[Authorize]
public class RidesController(RideService rides) : ApiControllerBase
{
    /// <summary>Book a ride. Pick startsAt from the car's slots endpoint. The payment is held until the driver confirms.</summary>
    [EnableRateLimiting(RateLimits.Quotes)]
    [HttpPost]
    [Authorize(Policy = Policies.Rider)]
    public async Task<ActionResult<RideDto>> Create(CreateRideRequest request, CancellationToken ct)
    {
        var ride = await rides.CreateAsync(CurrentUserId, request, ct);
        return CreatedAtAction(nameof(Get), new { rideId = ride.Id }, ride);
    }

    /// <summary>
    /// Price of a destination ride before booking: driving distance × the car's price per km, and how long
    /// the ride blocks the driver (pass that to the slots endpoint with type=destination).
    /// </summary>
    [EnableRateLimiting(RateLimits.Quotes)]
    [HttpPost("quote")]
    [Authorize(Policy = Policies.Rider)]
    public Task<RideQuoteDto> Quote(RideQuoteRequest request, CancellationToken ct) => rides.QuoteAsync(CurrentUserId, request, ct);

    /// <summary>The current user's rides: as rider for riders, as driver for drivers.</summary>
    [HttpGet]
    public Task<PagedResult<RideDto>> List(CancellationToken ct, RideListView view = RideListView.Upcoming, int page = 1, int pageSize = 20) =>
        rides.ListAsync(CurrentUserId, CurrentUserRole, view, page, pageSize, ct);

    /// <summary>One ride (only visible to its rider and driver).</summary>
    [HttpGet("{rideId:guid}")]
    public Task<RideDto> Get(Guid rideId, CancellationToken ct) => rides.GetAsync(CurrentUserId, rideId, ct);

    /// <summary>Rider only: what the app needs to show the payment sheet for a ride that's waiting for payment.</summary>
    [HttpGet("{rideId:guid}/payment-sheet")]
    [Authorize(Policy = Policies.Rider)]
    public Task<PaymentSheetDto> PaymentSheet(Guid rideId, CancellationToken ct) => rides.GetPaymentSheetAsync(CurrentUserId, rideId, ct);

    /// <summary>
    /// Rider only: call after the payment sheet finishes. Checks the payment with the provider and,
    /// once the money is held, sends the request to the driver (status becomes "requested").
    /// </summary>
    [HttpPost("{rideId:guid}/payment/sync")]
    [Authorize(Policy = Policies.Rider)]
    public Task<RideDto> SyncPayment(Guid rideId, CancellationToken ct) => rides.SyncPaymentAsync(CurrentUserId, rideId, ct);

    /// <summary>Driver accepts a ride request. The rider's payment is captured.</summary>
    [HttpPost("{rideId:guid}/confirm")]
    [Authorize(Policy = Policies.Driver)]
    public Task<RideDto> Confirm(Guid rideId, CancellationToken ct) => rides.ConfirmAsync(CurrentUserId, rideId, ct);

    /// <summary>Driver turns down a ride request. The hold on the rider's card is released.</summary>
    [HttpPost("{rideId:guid}/decline")]
    [Authorize(Policy = Policies.Driver)]
    public Task<RideDto> Decline(Guid rideId, ReasonRequest request, CancellationToken ct) =>
        rides.DeclineAsync(CurrentUserId, rideId, request.Reason, ct);

    /// <summary>
    /// Rider: full refund if a confirmed ride is cancelled at least Rides:FreeCancellationHours (12h) before the start,
    /// otherwise no refund (the driver is paid their share). Driver: the rider always gets a full refund.
    /// </summary>
    [HttpPost("{rideId:guid}/cancel")]
    public Task<RideDto> Cancel(Guid rideId, ReasonRequest request, CancellationToken ct) =>
        rides.CancelAsync(CurrentUserId, rideId, request.Reason, ct);

    /// <summary>Change where to meet. AgreedLocation: either side. DriverComesToRider: rider only, within the driver's radius.</summary>
    [HttpPut("{rideId:guid}/meeting-point")]
    public Task<RideDto> UpdateMeetingPoint(Guid rideId, UpdateMeetingPointRequest request, CancellationToken ct) =>
        rides.UpdateMeetingPointAsync(CurrentUserId, rideId, request, ct);

    /// <summary>Driver starts the ride (from 30 minutes before the start time).</summary>
    [HttpPost("{rideId:guid}/start")]
    [Authorize(Policy = Policies.Driver)]
    public Task<RideDto> Start(Guid rideId, CancellationToken ct) => rides.StartAsync(CurrentUserId, rideId, ct);

    /// <summary>Driver finishes the ride.</summary>
    [HttpPost("{rideId:guid}/complete")]
    [Authorize(Policy = Policies.Driver)]
    public Task<RideDto> Complete(Guid rideId, CancellationToken ct) => rides.CompleteAsync(CurrentUserId, rideId, ct);

    /// <summary>Rate the other person after a completed ride (once each).</summary>
    [HttpPost("{rideId:guid}/reviews")]
    public async Task<ActionResult<ReviewDto>> AddReview(Guid rideId, CreateReviewRequest request, CancellationToken ct)
    {
        var review = await rides.AddReviewAsync(CurrentUserId, rideId, request, ct);
        return CreatedAtAction(nameof(Get), new { rideId }, review);
    }
}
