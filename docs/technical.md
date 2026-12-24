# Technical documentation

How to run, configure, test, deploy and change BrmBrm. The big picture is in [architecture.md](architecture.md); product behaviour is in [functional.md](functional.md).

## Repositories

| Repo | What | Stack |
|---|---|---|
| [yesssirskii/brmbrm](https://github.com/yesssirskii/brmbrm) | Backend API | .NET 10, ASP.NET Core controllers, EF Core 10, PostgreSQL, Stripe.net, JWT |
| [yesssirskii/brmbrm-ios](https://github.com/yesssirskii/brmbrm-ios) | iPhone app | SwiftUI, iOS 26+, Observation, MapKit/CoreLocation, Stripe PaymentSheet (SPM) |

Both are public: secrets never go in git. Branches: `main` (future production) ← `dev` (Railway Dev, TestFlight) ← `feature/*`.

## Backend

### Running locally

You need the .NET 10 SDK and PostgreSQL (Homebrew is fine).

```bash
brew services start postgresql@18
createuser -s postgres          # once: the connection string uses the "postgres" role
dotnet run --project brmbrm
```

In Development the API creates the database, applies migrations and seeds demo data. It listens on `http://*:5105` so a real iPhone on the same Wi-Fi can reach it at `http://<your-mac>.local:5105`.

- API: http://localhost:5105 · Swagger: `/swagger` · Scalar: `/scalar` · OpenAPI: `/openapi/v1.json` (Development only)
- Log in with `POST /api/auth/login`, then **Authorize** with the `accessToken`.

Demo accounts (password `Password123!` locally; on Dev it's the Railway secret `Database__DemoPassword`): `rider@joyridr.dev`, `driver@joyridr.dev`, `driver2@joyridr.dev`, `admin@joyridr.dev`.

### Project layout

```
brmbrm/
├── Controllers/   HTTP layer, one service call per action
├── Services/      Business logic; throws ApiException
├── Interfaces/    IPaymentProvider, IPushSender, IEmailSender, IFileStorage
├── DTOs/          Request/response records
├── Models/        EF entities (+ Enums/)
├── Data/          AppDbContext, Configurations/, Migrations/, DevSeeder
├── Common/        Options classes, ApiException, Geo, helpers
└── Program.cs     DI, auth, JSON, OpenAPI, which implementation to use
brmbrm.Tests/     xUnit unit tests
docs/              This documentation
```

Inside Controllers, Services, Interfaces, DTOs and Models, files are grouped per feature (Auth, User, Driver, Car, Schedule, Ride, Payment, Chat, Notification, Moderation, Admin, Storage, Email, Health). Namespaces stay flat (`BrmBrm.Services`, ...).

### Configuration

Settings come from `appsettings.json`, then `appsettings.{Environment}.json`, then user-secrets (Local) or environment variables (Railway; `Section__Key`).

| Section | Keys | Notes |
|---|---|---|
| `ConnectionStrings` | `Default` | Railway builds it from `${{Postgres.PG*}}` references |
| `Jwt` | `Issuer`, `Audience`, `SigningKey` (≥ 32 chars, secret), `AccessTokenMinutes` (15), `RefreshTokenDays` (30) | |
| `Rides` | `MinLeadTimeMinutes` 120, `MaxAdvanceDays` 60, `Min/MaxDurationMinutes` 30/240, `StepMinutes` 30, `DriverResponseHours` 24, `DriverReminderMinutes` 60, `PaymentWindowMinutes` 15, `FreeCancellationHours` 12, `AutoCompleteAfterMinutes` 60, `TimedOutVisibleDays` 7, `MaxDestinationKm` 400, `MaxDestinationDurationMinutes` 480 | `RideOptions` |
| `Stripe` | `SecretKey`, `PublishableKey`, `WebhookSecret`, `ConnectWebhookSecret`, `ApplePayMerchantId` (`merchant.org.joyridr`), `MerchantCountryCode` (HR), `MerchantDisplayName` | No `SecretKey` → `FakePaymentProvider` |
| `Payouts` | `CommissionPercent` 15, `TransferDelayMinutes` 15 | `PayoutOptions` |
| `AppleMaps` | `TeamId`, `KeyId`, `PrivateKey` (the Maps key's .p8 text; `\n` escapes are fine) | Not set → `FakeRouteService` (straight line × 1.3 at 60 km/h) |
| `Apns` | `TeamId`, `KeyId`, `PrivateKey` (the APNs key's .p8 text), `BundleId` (`net.joyridr-ios`) | Not set → `LoggingPushSender` |
| `Email` | `ResendApiKey`, `From`, `AlertTo` (gets an email when a refund or payout fails, a payment is disputed or someone is reported; empty = only logged), `PasswordResetTemplateId` (a published Resend template with the variables `NAME`, `CODE` and `MINUTES`) | No key → `LoggingEmailSender`. No template id, or Resend refuses the template → the design built into `AuthService` |
| `Database` | `MigrateOnStartup`, `SeedDemoData`, `DemoPassword` | Both on in Development and Dev; Production migrates and never seeds |
| `BackgroundJobs` | `Enabled` (true) | Turns `RideExpiryWorker` off |
| `RateLimiting` | `PermitsPerMinute` (300), `AuthPermitsPerMinute` (10), `UploadsPerMinute` (20), `MessagesPerMinute` (30), `QuotesPerMinute` (60) | `RateLimits`. The first counts every request, per user, or per IP when logged out. Auth is always per IP; the others are per user and come on top. `/health` and the Stripe webhooks have no limit. Over the limit: 429, code `too_many_requests`, with `Retry-After`. Counted in memory, per instance |

**Startup checks** (`StartupConfigCheck`, run before the app starts): in every environment a live Stripe secret key with a test publishable key (or the reverse) stops the app, and a live key outside Production logs a warning. In `Production` the app also refuses to start without `ConnectionStrings:Default`, all four `Stripe:*` keys (live, not test), `Apns:*`, `AppleMaps:*`, `Email:ResendApiKey`, or with a `resend.dev` sender or `SeedDemoData` on, because each of those would otherwise fall back to a fake or a log.

User-secrets ids: `brmbrm-api` (Local), `brmbrm-api-dev` (the Dev launch profile on the Mac, which talks to the Railway database through `railway connect Postgres --tunnel-only`).

### Database and migrations

- Tables are `snake_case`; enums are strings; `rides.xmin` is a concurrency token.
- Migrations must leave the previous version of the API working: add columns and tables, but drop or rename them only in a later release. Otherwise a rollback breaks (see [Rolling back](#rolling-back-a-release)).
- Starting instances take turns migrating (`StartupLock`, a Postgres advisory lock).
- `ex_rides_driver_no_overlap` (hand-written in `AddRideOverlapConstraint`) prevents overlapping active rides per driver. If `Ride.BlockingStatuses` changes, update that SQL too.

```bash
dotnet ef migrations add AddSomething --project brmbrm -o Data/Migrations
dotnet ef database update --project brmbrm     # or just run the app in Development
```

### API map

All endpoints except `/api/auth/*` and `/health` need `Authorization: Bearer <accessToken>`. Errors are RFC 7807 ProblemDetails with a `code` (e.g. `slot_unavailable`, `outside_service_area`).

**Offensive language**: `ContentFilter.EnsureAllowed(text)` (in `Common/`) answers 400 `objectionable_content` when text contains a word from `Common/ContentFilter.txt`. Call it, before saving anything, for every new field with text that other users read; for edits pass the saved text too. The format of the list is explained at its top. `ContentFilterTests` has the sentences that must be blocked and the ones that must pass; add one when you change the list.

| Area | Endpoints |
|---|---|
| Auth | `POST /api/auth/register` · `login` · `refresh` · `forgot-password` · `reset-password` · `logout` |
| Me | `GET/PUT /api/me` · `PUT /api/me/language` · `PUT /api/me/rider-profile` · `POST /api/me/avatar` · `POST /api/me/delete` |
| Drivers | `GET/PUT /api/drivers/me` · `GET /api/drivers/me/cars` · `GET /api/drivers/{id}` |
| Payouts | `GET /api/drivers/me/payouts` · `POST …/onboarding-link` · `POST …/dashboard-link` · `GET /api/payouts/stripe/return` and `/refresh` (redirect to `brmbrm://payouts`) |
| Schedule | `GET/PUT /api/drivers/me/schedule` · `GET/POST/DELETE /api/drivers/me/time-off` · `GET /api/drivers/{id}/schedule` · `GET /api/cars/{id}/slots?date=&durationMinutes=&type=joyride|destination` |
| Cars | `GET /api/cars/nearby` · `GET /api/cars/{id}` · `POST/PUT/DELETE /api/cars` · `POST/DELETE /api/cars/{id}/photos` |
| Rides | `POST /api/rides/quote` · `POST /api/rides` · `GET /api/rides?view=` · `GET /api/rides/{id}` · `GET …/payment-sheet` · `POST …/payment/sync` · `POST …/confirm` · `decline` · `cancel` · `start` · `complete` · `PUT …/meeting-point` · `POST …/reviews` |
| Chat | `GET/POST /api/conversations` · `GET …/unread-count` · `GET …/{id}` · `GET/POST …/{id}/messages` · `POST …/{id}/read` |
| Notifications | `GET /api/notifications` · `GET …/unread-count` · `POST …/{id}/read` · `POST …/read-all` · `DELETE /api/notifications` (clear the inbox) · `POST/DELETE /api/devices` |
| Moderation | `GET/POST/DELETE /api/blocks` · `POST /api/reports` |
| Admin | `GET /api/admin/cars` · `cars/all` · `rides` · `POST …/cars/{id}/approve` · `reject` · `POST …/drivers/{id}/verify` · `GET …/reports` · `POST …/reports/{id}/dismiss` · `remove-content` · `POST …/users/{id}/ban` |
| Webhooks | `POST /api/payments/stripe/webhook` · `POST /api/payments/stripe/connect-webhook` |

JSON is camelCase, enums are camelCase strings, dates are ISO 8601 (possibly with fractional seconds).

### Payments (Stripe)

- `POST /api/rides` inserts the ride, then creates a PaymentIntent with `capture_method=manual` (idempotency key `ride-{id}-authorize`).
- The app shows Stripe's PaymentSheet (`GET …/payment-sheet`), then calls `POST …/payment/sync`. The webhook does the same on the server, so either path moves the ride to Requested.
- Confirm → capture. Decline / expiry / rider cancel before confirm → cancel the intent. Cancellation after capture → refund (full or none, see functional docs).
- **Refunds** are saved as `RefundPending` first and then sent to Stripe; `RideExpiryWorker` retries unfinished ones after 5 minutes. `RefundPending` and `Disputed` are internal: the API shows them as `refunded` and `captured`, because installed apps can't read new values.
- Captures and releases happen with the ride's row locked and can be repeated. Releasing a payment that turns out to be captured refunds it.
- Webhook events: `payment_intent.amount_capturable_updated`, `payment_intent.payment_failed`, `payment_intent.canceled`, `charge.refunded`, `charge.dispute.created`, `charge.dispute.closed` (the last three stop the driver's payout after a dashboard refund or during a dispute), signed with `Stripe__WebhookSecret`.
- PaymentIntents carry `transfer_group = ride-{id}`; capture stores the charge id on `Payment.ChargeId`.
- Both webhooks ignore (with a 200 and a warning in the log) events whose `livemode` doesn't match the secret key's mode, so a test endpoint pointed at the production host, or the reverse, can't move rides or accounts.

### Driver payouts (Stripe Connect)

- **Model**: Connect *separate charges and transfers* to driver accounts created with **Accounts v2** (Stripe blocks v1 account creation for new Connect platforms). The rider's money lands in BrmBrm's balance; the driver's share is moved with a Transfer.
- **Split**: when a payment is created, `RidePricing.Split` stores `PlatformFeeAmount` (15%, rounded to cents) and `DriverAmount` (the rest) on `Payment`, so fee + share always equals the price.
- **Onboarding**: `POST /api/drivers/me/payouts/onboarding-link` creates the driver's account if needed (`POST /v2/core/accounts`: `recipient` configuration with `stripe_balance.stripe_transfers`, Express dashboard, individual in `MerchantCountryCode`, EUR, BrmBrm as fee and loss collector) and returns a hosted v2 Account Link (`account_onboarding`). Its return/refresh URLs are API endpoints that redirect to `brmbrm://payouts`, so the app's `ASWebAuthenticationSession` closes itself. `account.updated` and `capability.updated` on the Connect webhook (signed with `Stripe__ConnectWebhookSecret`) set `DriverProfile.PayoutsEnabled` from the v1 account's `payouts_enabled` (v2 accounts send `capability.updated`, not always `account.updated`); the status is also refreshed whenever the driver opens Payouts.
- **When**: `Payment.TransferDueAt` = completion or the booked end, whichever is later, + `TransferDelayMinutes`; the same from the booked end for a late rider cancellation. Banned drivers are skipped. Refunded payments never get one.
- **Worker**: `PayoutService.ProcessDueTransfersAsync` (every minute, from `RideExpiryWorker`) transfers due, captured, untransferred payments to drivers with `PayoutsEnabled` (`source_transaction` = the charge, idempotency key `ride-{id}-transfer`), then notifies `PayoutSent`. A failure stores `TransferFailureReason` and retries an hour later. Drivers without payouts get one `PayoutSetupNeeded` reminder per waiting period; their payouts go out once setup is done. Booking isn't blocked for drivers without payouts.
- **Stripe setup**: Connect enabled; a webhook endpoint `…/api/payments/stripe/connect-webhook` listening to **Connected accounts** with `account.updated` and `capability.updated`, its signing secret in `Stripe__ConnectWebhookSecret`. Accounts v2 needs no extra switch.
- **v1 calls kept**: status (`GET /v1/accounts`), Express dashboard login links and transfers are v1 and work with v2 accounts. Older accounts created with v1 keep working.
- **Not automated**: reversing a transfer after a dispute; do it in the Stripe dashboard.

### Destination rides and routing

- `IRouteService` gives driving distance and time. `AppleMapsRouteService` signs an ES256 JWT with the Maps key (`Es256Jwt`), swaps it for an access token at `maps-api.apple.com/v1/token` (cached), then calls `/v1/directions`; routes are cached briefly by rounded coordinates.
- `POST /api/rides/quote` and `POST /api/rides` (type `destination`) both compute the route on the server: distance rounded to 0.1 km, price = `Car.PricePerKm` × km (snapshotted on the ride), length = driving time rounded up to 30 min. The client's duration and price are ignored.
- Pickup must be *Pick me up* (inside the service radius) or *I'll come to the driver* (the driver's base). Errors: `destination_not_offered`, `invalid_meeting_point`, `no_route`, `destination_too_close` (< 1 km), `destination_too_far`, `meeting_point_fixed` (changing a destination ride's pickup).
- Test cards: `4242 4242 4242 4242`, `4000 0025 0000 3155` (3-D Secure), `4000 0000 0000 0002` (declined).
- Apple Pay works in test mode with merchant `merchant.org.joyridr`. Live mode keeps the same merchant id and entitlement; it needs a Stripe-issued Apple Pay certificate that live mode accepts (see [Going live with Stripe](#going-live-with-stripe)).

### Push notifications (APNs)

- The app asks for permission after sign-in and registers its token with `POST /api/devices {token, environment}`. `environment` is `sandbox` for builds run from Xcode (and the Simulator) and `production` for TestFlight / App Store builds; the app reads it from its provisioning profile. Logout calls `DELETE /api/devices/{token}` before the session is dropped; deleting an account removes its tokens.
- Every inbox notification (`NotificationService.Add` → `SendPushesAsync`) and every chat message (`PushAsync`) becomes a push to all of the user's devices. Data keys next to `aps`: `type`, `notificationId`, `rideId`, `carId`, or `conversationId`/`messageId` for chat. `badge` = unread inbox count, `thread-id` = the ride id.
- The texts are in `NotificationTexts`, English and Croatian side by side, picked by `User.Language` (`PUT /api/me/language`, sent by the app after login and when the language changes). A new notification needs both.
- `ApnsPushSender` talks HTTP/2 to `api.push.apple.com` or `api.sandbox.push.apple.com` per token, signs with the .p8 key (`Es256Jwt`, reused for 50 min), and sends `apns-topic` = bundle id, `apns-push-type: alert`, `apns-priority: 10`. Tokens Apple rejects (410 / `BadDeviceToken` / `Unregistered`) are deleted. A failed push never fails the request.
- The app shows banners while open, refreshes the bell when a push arrives, keeps the icon badge in step with the unread count, and opens the ride or chat when a push is tapped. It still polls every 2 minutes in case pushes are off.
- Try it on the Simulator without a key: `xcrun simctl push booted net.joyridr-ios payload.apns`.

### Background jobs

`RideExpiryWorker` runs `RideService.ExpireStaleAsync` every minute: expires unpaid bookings (after asking Stripe: a booking whose money is held becomes a request instead) and unanswered requests (releasing holds), sends driver reminders, cancels confirmed rides never started (full refund) and auto-completes started rides. It then runs `PayoutService` (due transfers and payout-setup reminders). `EmailDispatcher` sends queued emails.

### Tests and CI

```bash
dotnet test
# with the database tests (they create and drop their own databases on this server):
BRMBRM_TEST_DB="Host=localhost;Port=5432;Username=postgres" dotnet test
```

`MoneyFlowTests`, `SessionTests`, `StripeWebhookTests` and `PrivacyTests` run the real services and Stripe provider against Postgres and a stubbed Stripe; `ApiTests` starts the whole API and calls it over HTTP. Without `BRMBRM_TEST_DB` they're skipped; CI always runs them.

xUnit unit tests (`brmbrm.Tests`) cover scheduling, geo, pricing (hourly, per km, commission split), route fallbacks, the Apple Maps JWT, payout status, the APNs sender (hosts, headers, payload, rejected tokens) and the startup configuration checks. GitHub Actions (`.github/workflows/ci.yml`) builds, tests and builds the Docker image on pushes and PRs to `dev` and `main`.

### Deployment (Railway Dev)

- Railway project "brmbrm", environment "dev" (EU West). Services: `Postgres` (private only) and the API (`brmbrm`), built from the root `Dockerfile`, deploying branch `dev` after CI passes ("Wait for CI").
- Variables: `ASPNETCORE_ENVIRONMENT=Dev`, `ConnectionStrings__Default`, `Jwt__SigningKey`, `Database__DemoPassword`, `Stripe__*` (incl. `Stripe__ConnectWebhookSecret`), `Email__*`, `AppleMaps__TeamId/KeyId/PrivateKey`, `Apns__TeamId/KeyId/PrivateKey`.
- Volume at `/app/wwwroot/uploads` for photos. Domain: https://brmbrm-dev.up.railway.app. The pre-rename https://joyridr-dev.up.railway.app points at the same service, for TestFlight builds made before the rename; remove it once none are in use.
- Docker isn't installed on the Mac, so the Dockerfile is only checked by CI and Railway.

### Deployment (Railway Production)

Not created yet. The plan:

- Railway project "brmbrm", environment **production** (EU West), created fresh rather than duplicated from `dev`. Services: its own `Postgres` (private only, backups on) and the API, built from the root `Dockerfile`, deploying branch **`main`** after CI passes.
- Domain: `https://api.brmbrmapp.com` (Railway custom domain; Cloudflare CNAME `api`, DNS only). The iOS Release configuration points here.
- Variables: `ASPNETCORE_ENVIRONMENT=Production`, `ConnectionStrings__Default` (from `${{Postgres.PG*}}`), a new `Jwt__SigningKey` (never Dev's), live `Stripe__SecretKey`/`PublishableKey`/`WebhookSecret`/`ConnectWebhookSecret`, `Apns__TeamId/KeyId/PrivateKey` (a key of its own), `AppleMaps__TeamId/KeyId/PrivateKey`, `Email__ResendApiKey` and `Email__From` on brmbrmapp.com. No `Database__DemoPassword`: `appsettings.Production.json` migrates on startup and never seeds. A missing value stops the app (see the startup checks above), so a broken deploy fails instead of running on fakes.
- Volume at `/app/wwwroot/uploads` for photos.
- No demo accounts: the first admin is a normal sign-up promoted with SQL (`railway connect Postgres` in the production environment), and the App Review accounts are made by hand.
- Releases: a PR from `dev` into `main`, merged with a merge commit; hotfixes branch from `main` and are merged back into `dev`.

### Rolling back a release

For when a release breaks something in production. Going back takes minutes; look for the cause afterwards.

1. **Check that it's the release**: the API's log in Railway, and `/health` (503 means the API can't reach Postgres, which a rollback won't fix).
2. **Go back**: Railway › environment `production` › service `brmbrm` › **Deployments** › the last good deployment › **⋮** › **Rollback**. This restores its Docker image **and its variables**, so a variable changed since then has to be set again. Deployments older than the plan's retention can't be rolled back to; revert in git instead (step 4).
3. **Check it**: `/health` answers 200, then log in and open a ride in the app.
4. **Make git match**, or the next merge brings the problem back: branch from `main`, `git revert -m 1 <merge commit>`, PR into `main`, and merge `main` back into `dev`. When the fix is ready, revert that revert on `dev` first.

**The database isn't rolled back.** The older API runs on the newer tables, which works as long as migrations only add things. Never undo a migration by hand on production to get an old version running.

**If data was damaged**, stop the API first (Deployments › ⋮ › Remove), so no more rides or payments come in. Then restore under `Postgres` › **Backups** › **Restore** and deploy the staged change. Everything since that backup is gone from the database but not from Stripe, so compare the payments, refunds and transfers since then in the Stripe dashboard before starting the API again.

Money that already moved isn't undone by any of this: refund or reverse transfers in Stripe.

`main` is protected on GitHub: changes only through a PR with both CI checks green, no force pushes and no deletion, for admins too. In an emergency an admin can switch that off under Settings › Branches.

### Going live with Stripe

Live keys go only on Production; Dev keeps test keys, because its database holds test-mode ids (`pi_…`, `acct_…`) that don't exist in live mode.

1. Activate the live account (business details, OIB, IBAN, 2-step login) and fill in the public details: statement descriptor `BRMBRM`, support contact, website `https://brmbrmapp.com` with terms, privacy and cancellation pages.
2. Connect (live): platform profile (marketplace), separate charges and transfers, BrmBrm responsible for fees and losses; branding (name, icon, colour).
3. Keys: `pk_live_…` and `sk_live_…`, or a restricted `rk_live_…` with write access to PaymentIntents, Refunds, Transfers, Accounts (v1 and v2) and Account Links, read on Charges. Paste them only into Railway.
4. Webhooks (live): `https://api.brmbrmapp.com/api/payments/stripe/webhook` on **Your account** with the six events above, payload format Snapshot → `Stripe__WebhookSecret`; `https://api.brmbrmapp.com/api/payments/stripe/connect-webhook` on **Connected accounts** with `account.updated` and `capability.updated` → `Stripe__ConnectWebhookSecret`.
5. Payment methods (live): cards and Apple Pay on.
6. Apple Pay: in live mode open Settings › Payment methods › Apple Pay › iOS certificates. If `merchant.org.joyridr` is listed with a valid certificate, nothing more is needed. Otherwise add it, upload Stripe's CSR under the merchant id's *Apple Pay Payment Processing Certificate* in the Apple Developer portal, and upload the `.cer` back to Stripe. Note its expiry (about 25 months).
7. Before the first real rider: one live ride with your own card (book, confirm, complete, transfer to a real driver account), one refund, and both webhooks showing 2xx deliveries.

## iOS app

### Running

1. Start the backend locally.
2. Open `brmbrm-ios.xcodeproj`, choose the **BrmBrm Local** scheme and run on a Simulator. Set a location near the demo cars (Features › Location › Custom Location… `45.8131, 15.9775`).
3. Log in with a demo account.

### Build configurations and schemes

| Configuration | Flags | `BRMBRM_API_URL` | Used by |
|---|---|---|---|
| Local | `DEBUG LOCAL` | `http://M2-MacBook-Air.local:5105` (Simulator uses `localhost:5105`) | BrmBrm Local scheme |
| Dev | `DEBUG` | `https://brmbrm-dev.up.railway.app` | BrmBrm Dev scheme (run) |
| TestFlight | — (optimized like Release) | `https://brmbrm-dev.up.railway.app` | Archives of BrmBrm Local and BrmBrm Dev (TestFlight testers on Railway Dev) |
| Release | — | `https://api.brmbrmapp.com` | BrmBrm Prod scheme (run and archive): App Store builds on Production |

Both kinds of archive share the bundle id and App Store Connect record; tell them apart by build number. Until Production is up, Release builds can't reach their API.

Bundle id `net.joyridr-ios`, team `5H7T3AKKZY`. Entitlements: Apple Pay (`merchant.org.joyridr`). A `BRMBRM_API_URL` environment variable in the scheme overrides the URL.

Only the Local configuration has a Local Network usage description (for a phone reaching the API on the Mac over Wi-Fi), so Dev and Release builds never show that prompt. Release still points at Railway Dev until a production backend exists.

`PrivacyInfo.xcprivacy` must match the App Store privacy labels: it declares the data the app collects (name, email, phone, precise location, photos, chat messages, other user content, user id, payment info, purchase history, and Stripe's product-interaction analytics, all linked to the user and none used for tracking) and the required-reason APIs it uses (UserDefaults, reason `CA92.1`, for the language setting, the place chosen in Explore and the rides whose payment is being confirmed). Update both when the app starts collecting something new.

### Layout

```
brmbrm-ios/
├── App/            Entry point, AppDelegate (push token and taps), RootView (auth vs rider vs driver)
├── Core/           Networking (APIClient), Auth (TokenStore, SessionStore), Push (PushService, PushRouter), Location, Localization, Images, AppConfig
├── Models/         Codable mirrors of the API's JSON
├── Services/       One struct per API area; every endpoint call lives here
├── DesignSystem/   Theme, fonts, components
├── Localization/   en.json, hr.json
└── Features/       Auth, Rider, Booking, Driver (Cars, Schedule, Location, Rides), Chat, Notifications, Profile, Moderation, Admin
```

A screen owns an `@Observable` model, the model calls a service, the service calls `APIClient`. `APIClient` refreshes the access token once on a 401.

### Localization

Strings live in `Localization/en.json` and `hr.json` (nested keys, `{{name}}` placeholders, one/few/other plurals) and are read with `t("section.key", [args])`. English is the fallback. Don't use String Catalogs. Stripe's payment sheet and iOS prompts don't use these files: `Localizer` passes the chosen language to iOS (`AppleLanguages`), which applies it the next time the app starts.

### Tests

`brmbrm-iosTests` (Swift Testing) and `brmbrm-iosUITests`. Run them from Xcode or `xcodebuild test -scheme "BrmBrm Local" -destination 'platform=iOS Simulator,name=iPhone 17'`.

## Website

`website/` holds the public site, brmbrmapp.com: landing page, `/privacy`, `/terms` and `/support`, in English and in Croatian under `/hr`. It is plain HTML and one CSS file in `website/public`, with no build step, cookies or scripts. The header and footer are repeated in every page, so change them everywhere.

- **Try it locally**: `cd website && npx wrangler dev`.
- **Hosting**: a Cloudflare Worker that only serves static files (`website/wrangler.jsonc`, which also attaches the domain). Connect the repo once in Cloudflare (Workers & Pages › Create › Import a repository) with production branch `dev`, root directory `website`, no build command and deploy command `npx wrangler deploy`. Every push to `dev` then publishes it.
- **Email header**: `website/public/email/header.png` is the header image in the email template kept in Resend. Emails already sent load it from the site, so keep its address.
- **Contact email**: support@brmbrmapp.com, forwarded with Cloudflare Email Routing.
- **Legal pages are drafts** until a legal operator exists. To finish them, in both languages: replace the highlighted placeholder with the name, address and OIB, remove the draft line and the `noindex` tag, and set the date.
- The legal and support pages describe how the app behaves (prices, refunds, commission, data collected, account deletion). Update them in both languages when that changes.

## The rename from JOYRIDR to BrmBrm

The app was called JOYRIDR until December 2026. What changed and what deliberately didn't:

**Renamed:** the app's display name and wordmark, every user-facing string (en/hr), email sender name and texts, Stripe `MerchantDisplayName`, the API title, C# namespaces (`BrmBrm.*`), solution/project/test names (`brmbrm.sln`, `brmbrm/`, `brmbrm.Tests/`, `brmbrm.dll`), the Docker image tag, user-secrets ids (`brmbrm-api`, `brmbrm-api-dev`), the local database name (`brmbrm`), the iOS target/module/scheme names (`brmbrm-ios`, "BrmBrm Local/Dev"), the `brmbrm://` URL scheme, the GitHub repos, the Railway project and service (`brmbrm`) and its domain (`brmbrm-dev.up.railway.app`), the local folders. "JoyRider"/"JoyDriver" in user-facing text became "rider"/"driver".

**Kept on purpose** (invisible to users, and changing them breaks something):
- Bundle id `net.joyridr-ios`: fixed for the App Store Connect record, and it's the APNs topic.
- Apple Pay merchant `merchant.org.joyridr`: a new one needs a new Stripe certificate.
- Keychain service `com.joyridr.auth`: changing it signs everyone out.
- JWT issuer `joyridr` / audience `joyridr-ios`: changing them invalidates every token.
- Role values `JoyRider` / `JoyDriver` in the API and database, and the `joy_riders` / `joy_drivers` tables: installed builds and stored data use them.
- Demo accounts `@joyridr.dev`: existing databases already have them.

**Still to do for the new domain, `brmbrmapp.com`:** connect the website to Cloudflare (see [Website](#website)), Resend domain verification and the `Email__From` address, the support@ mailbox, App Store Connect name and URLs. The app's Terms and Privacy links (`AppConfig.swift`) already point at brmbrmapp.com, under `/hr` when the app is in Croatian.

