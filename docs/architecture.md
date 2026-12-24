# Architecture

How the parts of BrmBrm fit together. For what the product does see [functional.md](functional.md); for running and changing it see [technical.md](technical.md).

## System overview

```mermaid
flowchart LR
    subgraph iPhone
        App["BrmBrm iOS app<br/>SwiftUI"]
    end
    subgraph Railway["Railway (EU West)"]
        API["BrmBrm API<br/>ASP.NET Core .NET 10"]
        DB[("PostgreSQL")]
        Vol[["Volume<br/>/app/wwwroot/uploads"]]
    end
    Stripe["Stripe<br/>PaymentIntents · Connect"]
    Resend["Resend<br/>email"]
    AppleMaps["Apple Maps<br/>(on device)"]
    MapsAPI["Apple Maps Server API"]
    APNs["Apple Push<br/>Notification service"]

    App -- "HTTPS JSON + JWT" --> API
    App -- "PaymentSheet / Apple Pay" --> Stripe
    App -- "map picker, search, route drawing" --> AppleMaps
    App -- "payout setup (web session)" --> Stripe
    API --> DB
    API --> Vol
    API -- "authorize / capture / refund / transfers" --> Stripe
    Stripe -- "webhooks (payments, Connect)" --> API
    API -- "driving distance and time" --> MapsAPI
    API -- "password-reset codes" --> Resend
    API -- "pushes (HTTP/2)" --> APNs
    APNs -- "banners, badge" --> App
```

- **One backend, one client.** The iOS app is the only client. Admin features live inside the app (admin role) and call `/api/admin/*`.
- **Stateless API.** Every request carries a JWT access token. The only state outside Postgres is uploaded photos on a mounted volume.
- **Push, then fetch.** Notifications and chat messages are pushed through APNs; the app then fetches the details over the API. There are no sockets, and the app still polls slowly as a fallback when pushes are off.

## Backend

### Layers

```mermaid
flowchart TB
    C["Controllers<br/>routes, auth policies, status codes"] --> S["Services<br/>business rules"]
    S --> D["AppDbContext<br/>EF Core, snake_case"]
    S --> I["Interfaces<br/>IPaymentProvider · IRouteService · IPushSender · IEmailSender · IFileStorage"]
    I --> Impl["Stripe / Fake · AppleMaps / Fake · Logging · Resend / Logging · LocalFileStorage"]
    D --> PG[("Postgres")]
    W["Hosted services<br/>RideExpiryWorker · EmailDispatcher"] --> S
```

- **Controllers** are thin: one service call per action. `ApiControllerBase` gives them the current user id.
- **Services** own the rules and throw `ApiException` (turned into RFC 7807 ProblemDetails by `ApiExceptionHandler`).
- **DTOs** are records; entities never leave the API.
- **Interfaces** wrap outside systems. `Program.cs` picks the real implementation when its keys are configured and a fake or logging one otherwise, so Local runs with no accounts at all.
- **Feature folders** (Auth, Ride, Payment, ...) exist in Controllers, Services, Interfaces, DTOs and Models, but namespaces stay flat.

### Data

- PostgreSQL through EF Core code-first migrations (`Data/Migrations`), snake_case names, enums stored as strings.
- **Double booking is impossible at the database level**: a `btree_gist` exclusion constraint (`ex_rides_driver_no_overlap`) rejects overlapping active rides for one driver. The ride is inserted before any money moves, so the constraint is the lock.
- **Money and the database stay in step**: captures and releases run while the ride's row is locked (`FOR UPDATE`), and a refund is saved as `RefundPending` before Stripe is asked. Every Stripe call can be repeated, so the worker can finish whatever a crash cut short.
- **Optimistic concurrency** on rides through Postgres `xmin`, so a confirm and a cancel can't both win.
- Every user has a `users` row plus either a `joy_riders` or a `joy_drivers` row with the same id.

### Ride and payment state

```mermaid
sequenceDiagram
    participant R as Rider app
    participant API
    participant DB as Postgres
    participant S as Stripe
    participant D as Driver app

    R->>API: POST /api/rides
    API->>DB: insert ride (AwaitingPayment) — overlap constraint holds the slot
    API->>S: create PaymentIntent (capture_method=manual)
    API-->>R: ride + client secret
    R->>S: PaymentSheet (card / Apple Pay)
    R->>API: POST /rides/{id}/payment/sync
    S-->>API: webhook payment_intent.amount_capturable_updated
    API->>DB: Requested + notification for driver
    D->>API: GET /api/notifications (poll)
    D->>API: POST /rides/{id}/confirm
    API->>S: capture
    API->>DB: Confirmed + notification for rider
    D->>API: POST /rides/{id}/start, then complete
    API->>DB: Completed, Payment.TransferDueAt = booked end or now, whichever is later, + 15 min
    Note over API: RideExpiryWorker (every minute)
    API->>S: Transfer 85% to the driver's Connect account
    API->>DB: TransferId + PayoutSent notification
```

Destination rides add one step before booking: `POST /api/rides/quote` (and again inside `POST /api/rides`) asks the Apple Maps Server API for the driving route, and the price and length come from it. The app only draws the route.

Background work runs in `RideExpiryWorker` once a minute: unpaid bookings expire, unanswered requests expire (hold released), drivers get reminders, overdue rides are closed or auto-completed, due driver payouts are transferred and drivers without payout setup are reminded.

### Notifications

`NotificationService.Add` writes an inbox row in the same transaction as the change that caused it; `SendPushesAsync` runs after the save and hands each one to `IPushSender`. That is `ApnsPushSender` when an APNs key is configured (HTTP/2 to Apple, sandbox or production per device) and `LoggingPushSender` otherwise.

## iOS app

```mermaid
flowchart TB
    V["SwiftUI views"] --> M["@Observable models<br/>one per screen"]
    M --> Svc["Services<br/>one struct per API area"]
    Svc --> AC["APIClient<br/>JSON, errors, token refresh"]
    AC --> TS["TokenStore (Keychain)"]
    M -.-> SS["SessionStore<br/>(environment)"]
    M --> LP["LocationProvider<br/>CoreLocation + MapKit"]
    M --> PF["RidePaymentFlow<br/>Stripe PaymentSheet"]
```

- `RootView` switches between the auth flow, the rider app and the driver app based on `SessionStore`.
- Each screen has an `@Observable` model that calls a service; views re-render from model state.
- Strings come from `Localization/en.json` and `hr.json` through `t("key")`.
- Build configurations Local, Dev, TestFlight and Release set `BRMBRM_API_URL`; TestFlight builds are archived from the Dev scheme (TestFlight configuration, Railway Dev), App Store builds from the BrmBrm Prod scheme (Release, Production).

## Environments and delivery

```mermaid
flowchart LR
    F["feature/* branch"] -- PR --> Dev["dev"]
    Dev -- "GitHub Actions CI<br/>build, test, docker build" --> RW["Railway Dev<br/>API + Postgres"]
    Dev -- "Xcode archive (Dev scheme)" --> TF["TestFlight"]
    TF --> RW
    Dev -- "release PR" --> Main["main"]
    Main -- "CI" --> RP["Railway Production<br/>api.brmbrmapp.com (planned)"]
    Main -- "Xcode archive (BrmBrm Prod scheme)" --> AS["App Store"]
    AS --> RP
```

| | Local | Dev | Production (planned) |
|---|---|---|---|
| Backend | `dotnet run` on the Mac (`Development`) | Railway, Dockerfile, `ASPNETCORE_ENVIRONMENT=Dev` | Railway, same Dockerfile, `ASPNETCORE_ENVIRONMENT=Production`, branch `main` |
| Database | Homebrew Postgres | Railway Postgres (private network) | Its own Railway Postgres, no demo data |
| Secrets | `dotnet user-secrets` (`brmbrm-api`) | Railway variables | Railway variables, all required at startup |
| iOS | "BrmBrm Local" scheme | "BrmBrm Dev" scheme (TestFlight configuration), TestFlight | "BrmBrm Prod" scheme (Release configuration), App Store |
| Payments / email | Fake unless keys set | Stripe test mode (+ Connect), Resend | Stripe live mode (+ Connect), Resend on brmbrmapp.com |
| Routing | Fake (straight line) unless an Apple Maps key is set | Apple Maps Server API once `AppleMaps__*` is set | Apple Maps Server API |
| Push | Logged unless an APNs key is set (Xcode builds use the sandbox) | APNs once `Apns__*` is set (TestFlight builds use production) | APNs (production) |
