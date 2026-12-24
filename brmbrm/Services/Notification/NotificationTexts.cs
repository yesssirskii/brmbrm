using System.Globalization;
using BrmBrm.Common;
using BrmBrm.Models;
using BrmBrm.Models.Enums;

namespace BrmBrm.Services;

public record NotificationText(string Title, string Body);

/// <summary>
/// The words of every notification, in the language of the person who gets it (<see cref="User.Language"/>).
/// Croatian avoids forms that depend on gender, like the app does ("Vozač Ana K. prihvaća...").
/// </summary>
public static class NotificationTexts
{
    private static readonly string[] CroatianDays = ["ned", "pon", "uto", "sri", "čet", "pet", "sub"];

    private static NotificationText Pick(User to, NotificationText en, NotificationText hr) =>
        to.Language == Languages.Croatian ? hr : en;

    public static NotificationText RideRequested(User to, Ride ride)
    {
        var km = ride.DistanceKm ?? 0;
        var start = Start(to, ride);
        var respondBy = Time(to, ride, ride.RespondBy!.Value);
        return ride.Type == RideType.Destination
            ? Pick(to,
                new("New ride request 🔑",
                    $"Someone wants a destination ride ({km.ToString("0.#", CultureInfo.InvariantCulture)} km{Prefixed(" to ", ride.DestinationAddress)}) on {start}. Respond by {respondBy}."),
                new("Novi zahtjev za vožnju 🔑",
                    $"Vožnja do odredišta ({km.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',')} km{Prefixed(", ", ride.DestinationAddress)}), {start}. Odgovori do: {respondBy}."))
            : Pick(to,
                new("New ride request 🔑", $"Someone wants a ride on {start} for {ride.DurationMinutes} min. Respond by {respondBy}."),
                new("Novi zahtjev za vožnju 🔑", $"Vožnja od {ride.DurationMinutes} min, {start}. Odgovori do: {respondBy}."));
    }

    public static NotificationText RideRequestReminder(User to, Ride ride) => Pick(to,
        new("Ride request waiting ⏳",
            $"You still haven't answered the request for the {Car(ride)} on {Start(to, ride)}. It expires at {Time(to, ride, ride.RespondBy!.Value)}."),
        new("Zahtjev za vožnju čeka ⏳",
            $"Još nema odgovora na zahtjev za {Car(ride)}, {Start(to, ride)}. Istječe: {Time(to, ride, ride.RespondBy!.Value)}."));

    public static NotificationText RideConfirmed(User to, Ride ride)
    {
        var destination = ride.Type == RideType.Destination;
        return Pick(to,
            new("Ride confirmed! 🏁",
                $"{UserNames.Display(ride.Driver)} confirmed your {(destination ? $"destination ride{Prefixed(" to ", ride.DestinationAddress)}" : "ride")} in the {Car(ride)} on {Start(to, ride)}."),
            new("Vožnja potvrđena! 🏁",
                $"Vozač {UserNames.Display(ride.Driver)} prihvaća tvoju vožnju{(destination ? $" do odredišta{Prefixed(" ", ride.DestinationAddress)}" : "")}: {Car(ride)}, {Start(to, ride)}."));
    }

    public static NotificationText RideDeclined(User to, Ride ride) => Pick(to,
        new("Ride declined", $"Your ride in the {Car(ride)} on {Start(to, ride)} was declined. You haven't been charged."),
        new("Vožnja odbijena", $"Tvoja vožnja ({Car(ride)}, {Start(to, ride)}) je odbijena. Ništa ti nije naplaćeno."));

    /// <summary>The driver's account was closed before they answered.</summary>
    public static NotificationText RideCannotGoAhead(User to, Ride ride) => Pick(to,
        new("Ride declined", $"Your ride in the {Car(ride)} on {Start(to, ride)} can't go ahead. You haven't been charged."),
        new("Vožnja odbijena", $"Tvoja vožnja ({Car(ride)}, {Start(to, ride)}) ne može se održati. Ništa ti nije naplaćeno."));

    public static NotificationText CancelledByRider(User to, Ride ride) => Pick(to,
        new("Ride cancelled", $"{UserNames.Display(ride.Rider)} cancelled the ride on {Start(to, ride)}."),
        new("Vožnja otkazana", $"{UserNames.Display(ride.Rider)} otkazuje vožnju: {Start(to, ride)}."));

    public static NotificationText CancelledByDriver(User to, Ride ride) => Pick(to,
        new("Ride cancelled", $"{UserNames.Display(ride.Driver)} had to cancel your ride on {Start(to, ride)}. You'll get a full refund."),
        new("Vožnja otkazana", $"{UserNames.Display(ride.Driver)} mora otkazati tvoju vožnju: {Start(to, ride)}. Dobivaš povrat cijelog iznosa."));

    public static NotificationText MeetingPointUpdated(User to, User changedBy, string? address) => Pick(to,
        new("Meeting point updated", $"{UserNames.Display(changedBy)} changed the meeting point to {address ?? "a new location"}."),
        new("Novo mjesto susreta", $"{UserNames.Display(changedBy)} mijenja mjesto susreta: {address ?? "nova lokacija"}."));

    public static NotificationText RideStarted(User to, Ride ride) => Pick(to,
        new("Your ride has started 🏎️", $"Enjoy the {Car(ride)}!"),
        new("Tvoja vožnja je počela 🏎️", $"Uživaj u vožnji: {Car(ride)}!"));

    public static NotificationText RideCompleted(User to, Ride ride) => Pick(to,
        new("How was your ride?", $"Rate your ride with {UserNames.Display(ride.Driver)} in the {Car(ride)}."),
        new("Kakva je bila vožnja?", $"Ocijeni vožnju: {UserNames.Display(ride.Driver)}, {Car(ride)}."));

    public static NotificationText NewReview(User to, User author, int rating) => Pick(to,
        new("You got a new review", $"{UserNames.Display(author)} gave you {rating}★."),
        new("Nova recenzija", $"{UserNames.Display(author)} ti daje ocjenu {rating}★."));

    public static NotificationText ExpiredForRider(User to, Ride ride) => Pick(to,
        new("Ride request expired", $"The driver didn't respond in time for the {Car(ride)} on {Start(to, ride)}. You haven't been charged."),
        new("Zahtjev je istekao", $"Vozač nije odgovorio na vrijeme ({Car(ride)}, {Start(to, ride)}). Ništa ti nije naplaćeno."));

    public static NotificationText PaidTooLateForRider(User to, Ride ride) => Pick(to,
        new("Ride request expired", $"Your payment for the {Car(ride)} on {Start(to, ride)} was confirmed too late to send the request. You haven't been charged."),
        new("Zahtjev je istekao", $"Plaćanje je potvrđeno prekasno za slanje zahtjeva ({Car(ride)}, {Start(to, ride)}). Ništa ti nije naplaćeno."));

    public static NotificationText ExpiredForDriver(User to, Ride ride) => Pick(to,
        new("Ride request expired", $"You missed a ride request for the {Car(ride)} on {Start(to, ride)}."),
        new("Zahtjev je istekao", $"Zahtjev za vožnju je istekao bez odgovora ({Car(ride)}, {Start(to, ride)})."));

    public static NotificationText NotStartedForRider(User to, Ride ride) => Pick(to,
        new("Ride didn't happen", $"Your ride in the {Car(ride)} on {Start(to, ride)} was never started. You'll get a full refund."),
        new("Vožnja se nije održala", $"Tvoja vožnja ({Car(ride)}, {Start(to, ride)}) nije započeta. Dobivaš povrat cijelog iznosa."));

    public static NotificationText NotStartedForDriver(User to, Ride ride) => Pick(to,
        new("Ride closed", $"You didn't start the ride on {Start(to, ride)}, so it was closed and {UserNames.Display(ride.Rider)} got a full refund."),
        new("Vožnja zatvorena", $"Vožnja ({Start(to, ride)}) nije započeta pa je zatvorena. {UserNames.Display(ride.Rider)} dobiva povrat cijelog iznosa."));

    public static NotificationText PayoutSent(User to, Ride ride, decimal amount, string currency) => Pick(to,
        new("Payout on its way 💸", $"{Money(to, amount, currency)} for your ride on {Start(to, ride)} was sent to your payout account."),
        new("Isplata je na putu 💸", $"{Money(to, amount, currency)} za vožnju ({Start(to, ride)}) poslano je na tvoj račun za isplate."));

    public static NotificationText PayoutSetupNeeded(User to, IEnumerable<(decimal Amount, string Currency)> waiting)
    {
        var amounts = string.Join(" + ", waiting.Select(w => Money(to, w.Amount, w.Currency)));
        return Pick(to,
            new("Set up payouts to get paid", $"You have {amounts} waiting. Open Profile › Payouts to add your bank account."),
            new("Postavi isplate", $"Čeka te {amounts}. Otvori Profil › Isplate i dodaj svoj bankovni račun."));
    }

    public static NotificationText CarApproved(User to, Car car) => Pick(to,
        new("Your car is live! 🎉", $"Your {car.Make} {car.Model} was approved and riders can now book it."),
        new("Tvoj auto je objavljen! 🎉", $"{car.Make} {car.Model} je odobren i putnici ga sada mogu rezervirati."));

    /// <summary>A reason typed by an admin is passed on as it is, in whatever language they wrote it.</summary>
    public static NotificationText CarRejected(User to, Car car, string? reason) => Pick(to,
        new("Your car wasn't approved", reason ?? $"Your {car.Make} {car.Model} doesn't meet our sports/supercar requirements."),
        new("Auto nije odobren", reason ?? $"{car.Make} {car.Model} ne ispunjava naše uvjete za sportske i superautomobile."));

    // ---- helpers ----

    private static string Car(Ride ride) => $"{ride.Car.Make} {ride.Car.Model}";

    private static string Prefixed(string prefix, string? text) => string.IsNullOrEmpty(text) ? "" : prefix + text;

    private static string Money(User to, decimal amount, string currency)
    {
        var number = amount.ToString("0.00", CultureInfo.InvariantCulture);
        return $"{(to.Language == Languages.Croatian ? number.Replace('.', ',') : number)} {currency}";
    }

    private static string Start(User to, Ride ride) => Time(to, ride, ride.StartsAt);

    /// <summary>
    /// A time in the driver's time zone, since that's where the ride happens. The Croatian day names are
    /// written out here so the result doesn't depend on the culture data installed on the server.
    /// </summary>
    internal static string Time(User to, Ride ride, DateTimeOffset time)
    {
        var timeZoneId = ride.Driver?.DriverProfile?.TimeZoneId ?? ride.Car?.Driver?.TimeZoneId;
        var local = timeZoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var tz)
            ? TimeZoneInfo.ConvertTime(time, tz)
            : time;
        return to.Language == Languages.Croatian
            ? $"{CroatianDays[(int)local.DayOfWeek]} {local.Day}. {local.Month}. u {local.ToString("HH:mm", CultureInfo.InvariantCulture)}"
            : local.ToString("ddd d MMM 'at' HH:mm", CultureInfo.InvariantCulture);
    }
}
