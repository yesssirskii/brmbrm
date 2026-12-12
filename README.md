# BrmBrm API

Backend for **BrmBrm**: like Uber/Bolt, but you book a *joyride* in someone's sports car or supercar.

- **Riders** browse cars near them, pick a time from the driver's schedule, choose where to meet, and pay.
- **Drivers** list their cars (an admin approves each one), set a weekly schedule, and confirm or decline ride requests.
- Riders and drivers can **chat** with each other.

Stack: **.NET 10** Web API · **EF Core 10** + **PostgreSQL** · JWT auth · **Stripe**. The iOS app lives in [`brmbrm-ios`](https://github.com/yesssirskii/brmbrm-ios).

## Quick start

```bash
brew services start postgresql@18
createuser -s postgres          # once
dotnet run --project brmbrm    # creates the DB, migrates and seeds demo data in Development
dotnet test
```

Swagger: http://localhost:5105/swagger · Scalar: http://localhost:5105/scalar

## Documentation

- [Functional](docs/functional.md) — what the product does: roles, booking, payments, cancellations, notifications.
- [Technical](docs/technical.md) — running, configuration, API map, database, payments, deployment, the iOS app.
- [Architecture](docs/architecture.md) — how the backend, app, database and outside services fit together.
- [CLAUDE.md](CLAUDE.md) — working rules for Claude in this project.
