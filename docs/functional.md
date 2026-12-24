# Functional documentation

What BrmBrm does, from the point of view of the people using it. For how it is built see [architecture.md](architecture.md) and [technical.md](technical.md).

## The idea

BrmBrm is like Uber or Bolt, except that the rider books a **joyride**: time in someone's sports car or supercar. Drivers list their cars, riders find cars near them, book a time slot, pay in the app and meet the driver.

## Roles

| Role | Can |
|---|---|
| **Rider** (`JoyRider` in the API) | Browse cars nearby, book rides, pay, chat with drivers, cancel, review the ride. |
| **Driver** (`JoyDriver` in the API) | List cars (each needs admin approval), set a weekly schedule and time off, set a base location and service radius, confirm or decline requests, start and complete rides, chat with riders, review riders. |
| **Admin** | Approve or reject cars, verify drivers, see all rides and cars, handle reports, ban users. |

A user picks rider or driver when signing up. Admins are set up by the team.

## Accounts

- Sign up with email and password, after ticking a box to confirm being at least 18 and agreeing to the terms and privacy policy (the time of both is stored); log in; reset a forgotten password with a 6-digit code sent by email.
- Profile: name, username, profile photo, phone number.
- The phone number is optional. It can be added at sign-up or later in the profile, and is shown to the other side only while a ride is confirmed or in progress.
- Profile also links to Help and support, the Terms and the Privacy Policy.
- Delete account (Profile): open rides are closed with the usual refund rules and personal data is removed, including the meeting points and destinations of past rides.
- Block a user (no more bookings or chats between the two) and report a user, car, review or message.

## Drivers and cars

- **Cars**: make, model, year, colour, category, transmission, horsepower, 0–100, top speed, seats, description, licence plate, photos, a price per hour (€, for joyrides) and an optional price per km (€, for destination rides only; without it the car isn't offered for destination rides). The car editor labels the two prices by ride type and tells the driver that destination rides need a price per km, and the rider's car details show the price per km as the destination ride price.
- A new car is **pending** until an admin approves it; only approved, listed cars appear to riders. The driver is notified of approval or rejection.
- **Schedule**: a weekly schedule of working hours, plus one-off time off. Times are in the driver's time zone (default Europe/Zagreb).
- **Base location and service radius** (10/25/50/100 km): where the driver starts from, and how far they will drive to pick a rider up. The base is set from the phone's location or by choosing a place on the map; the driver's time zone follows it.
- **Accepting rides**: a driver can pause new bookings.
- **Payouts** (Profile › Payouts): the driver sets up a Stripe payout account once (identity and bank details on Stripe's own pages). See *Payouts* below.

## Finding and booking a ride

1. **Explore** shows cars near the rider, nearest first, with a green dot when the driver still has a free slot today and "Available tomorrow 10:00"-style hints otherwise. Cars without a price per km are marked "Joyrides only". Exact driver addresses are never shown here, and distances are measured from the driver's approximate area (about 1 km).
   The rider can search around **their location** or **a place they choose** on a map (a town or address), within 10, 30, 50 or 100 km. Distances are measured from there. The app remembers the chosen place until the rider changes it or logs out, and doesn't ask for the phone's location while one is chosen.
2. The rider opens a car, sees its details and the driver, and taps to book.
3. **New ride**: at the top the rider picks the **ride type** (only shown when the car has a price per km; otherwise a note says the car only has joyrides available):
   - **Joyride** (**Đir** in the Croatian app) — time in the car. Pick a day, a duration (30 min – 4 h) and a free start time.
   - **Destination ride** — a trip from a pickup point to a destination. The rider pins the destination on a map (and the pickup, if the driver should come to them). The backend works out the driving distance with Apple Maps; the price is **price per km × distance**, and the ride's length is the driving time rounded up to 30 minutes (max 8 h, 400 km). The rider sees the distance, driving time and full price, then picks a day and a free start time that fits that length.

   Free times come from the driver's schedule minus time off and other rides, on a 30-minute grid, at least 2 hours ahead and at most 60 days ahead.
4. **Meeting point**:
   - *Pick me up* — the driver comes to a spot the rider pins on the map (or their current location if they don't pin one; a pin is required when they found the car around a place they chose). It must be inside the driver's service radius, which the map shows.
   - *I'll come to the driver* — the driver's base address is revealed once the ride is confirmed.
   - *Agreed location* (joyrides only) — a spot the rider may pin on the map, which either side can change later.

   For destination rides the pickup is fixed once booked.
5. The full price is shown before requesting, together with the **cancellation rule**: "Free cancellation until <time> (12 h before). After that there's no refund." The rider pays with card or Apple Pay; the money is **held, not taken**. If the price changed since it was shown, nothing is booked and the rider sees the new price first.
6. The ride is now **requested** and the driver is notified (with the destination and distance for destination rides).

## Ride lifecycle

| Status | Meaning |
|---|---|
| Awaiting payment | Booked, payment sheet not finished, or paid and still being confirmed (the app then says so and keeps checking, and doesn't offer to pay again). The slot is held for 15 minutes; before giving it up, the backend checks with Stripe and sends the request on if the money is held. |
| Requested | Paid (held). Waiting for the driver. |
| Confirmed | Driver accepted. The money is taken now. |
| In progress | The driver started the ride (possible from 30 minutes before the start). |
| Completed | The driver finished it, or it was completed automatically 60 minutes after its booked end. |
| Declined | The driver said no. The hold is released. |
| Expired | Not paid in time, or the driver didn't answer within 24 hours (and never later than 1 hour before the start). The hold is released. |
| Cancelled | Cancelled by the rider, the driver or the system. |

- Drivers get a reminder before a request expires.
- A confirmed ride that the driver never starts is cancelled after its booked end and the rider is refunded in full. The rider doesn't have to wait: once the start time has passed and the driver hasn't started the ride, cancelling gives a full refund. (A driver whose rider doesn't show up should start the ride, so it isn't treated as a driver no-show.)

## Cancellation and refunds

- Rider cancels a **requested** ride: the hold is released, nothing is charged.
- Rider cancels a **confirmed** ride at least **12 hours** before the start: full refund. Later: no refund (the driver kept that time free), and the money is split between the driver and BrmBrm as for a completed ride.
- Driver cancels: always a full refund.
- The rule is shown before the rider requests a ride, on the ride's payment section, and again before the rider confirms a cancellation.

## Payouts

- BrmBrm keeps a **15% commission** of every charged ride. Stripe's card fee comes out of BrmBrm's part. The driver gets the rest.
- The driver's share is sent to their Stripe payout account **15 minutes after the ride is completed**, but never before its booked end. For a late rider cancellation (no refund), it's sent when the ride would have ended. Stripe then pays it to the driver's bank on its normal schedule.
- Refunded rides have no payout. A disputed payment holds the payout until the dispute is decided, a partly refunded one has to be paid out by hand, and a banned driver isn't paid automatically.
- If the driver hasn't finished payout setup yet, the payout waits and the driver is reminded; it's sent once setup is done.
- Drivers see each ride's price, BrmBrm fee, their share and the payout status in the ride details, and a list of payouts with totals in Profile › Payouts (with a link to their Stripe dashboard).

## After the ride

- Both sides can leave a review (1–5 stars and a comment). The other side is notified.

## Chat

- Riders and drivers can message each other from a car or a ride. The inbox shows unread counts. Blocked users can't chat.

## Offensive language

- Text that other users read is checked against a list of English and Croatian words: chat messages, reviews, ride notes, decline and cancel reasons, car descriptions, driver bios, names and usernames. Both languages are always checked.
- Slurs, sexual insults, strong swearing and clear threats are blocked; mild words are allowed. Blocked text isn't saved or sent. The writer is told that it contains language that isn't allowed and can change it.
- Real names that look like a blocked word (Dick, Balija) are on a list of exceptions and pass as a first name or surname. Someone whose name is still refused can write to support.
- Not checked: other languages and photos. Reports and blocks cover those.

## Notifications

Notifications appear in the app (bell icon, with an unread badge) and, once the user allows it, as push notifications on the iPhone, with the unread count on the app icon. Chat messages are pushed too but don't go in the bell. Notifications are created for:

| Event | Who is notified |
|---|---|
| Ride requested (paid) | Driver |
| Request about to expire | Driver |
| Ride confirmed / declined | Rider |
| Ride cancelled | The other side (both when the system closes it) |
| Ride expired | Rider and driver |
| Ride started / completed | Rider |
| Meeting point changed | The other side |
| New review | The person reviewed |
| Car approved / rejected | Driver |
| Payout sent | Driver |
| Payout waiting for setup | Driver |

Notifications are written in the language chosen in the app (English or Croatian), at the moment they're sent; older ones in the inbox don't change. With two phones on one account, the language set last counts. A reason typed by an admin or another user is shown as they wrote it.

Tapping a notification about a ride (in the app or on the lock screen) opens that ride; tapping a chat push opens the conversation. Logging out stops pushes to that phone. "Clear" deletes the whole inbox after a confirmation (it can't be undone).

## Admin

- Review pending cars (approve / reject with a reason), verify drivers.
- See all rides (filterable) and all cars.
- The team gets an email about every new report (without names or the reported text), because the app promises an answer within 24 hours.
- Review reports: dismiss, remove the content, or ban the user. A ban closes the user's open rides with refunds.
