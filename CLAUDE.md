# BrmBrm — instructions for Claude

## What this is
BrmBrm is an iOS app where riders book time in a driver's sports car.
- `brmbrm/` (this repo) — backend: ASP.NET Core (.NET 10) Web API, EF Core + Postgres, Stripe. GitHub: yesssirskii/brmbrm
- `brmbrm-ios/` (sibling folder) — SwiftUI iPhone app (iOS 26+), Stripe PaymentSheet. GitHub: yesssirskii/brmbrm-ios. Its `CLAUDE.md` imports this file.
- Docs: [`docs/functional.md`](docs/functional.md) (what the product does), [`docs/technical.md`](docs/technical.md) (how to run, configure and change it), [`docs/architecture.md`](docs/architecture.md) (how the pieces fit). Update them in the same PR as any change in behaviour.

## Git and GitHub
- Branches: `main` = future production; never branch from or merge into it unless told. `dev` = deployed to Railway Dev. Work on `feature/*`, `fix/*`, `chore/*`, `add/*` branches cut from an up-to-date `dev`.
- Claude may commit, push, open PRs into `dev` and merge them (`gh pr create --base dev`, `gh pr merge --merge`), then update local `dev`. Wait for CI to pass before merging.
- No Claude attribution anywhere: no `Co-Authored-By` lines, PR title = commit message, PR body empty (`--body ""`), no PR or issue comments.
- Both repos are PUBLIC: never commit secrets, keys, passwords, `.p8` files or real user data.
- Leave the user's untracked files alone unless asked.

## Environments
- Local: `ASPNETCORE_ENVIRONMENT=Development` on the Mac; iOS "BrmBrm Local" scheme.
- Dev: Railway project "brmbrm", service "brmbrm", environment "dev" (EU West), API at https://brmbrm-dev.up.railway.app (the old https://joyridr-dev.up.railway.app stays attached for TestFlight builds made before the rename), private Postgres (`railway connect Postgres`). Railway deploys `dev` after CI passes.
- TestFlight builds are Dev builds: "BrmBrm Dev" scheme from `dev`, talking to Railway Dev. Dev data is real tester data — don't wipe or reseed it.
- Secrets live in Railway variables or `dotnet user-secrets` (ids `brmbrm-api` for Local, `brmbrm-api-dev` for the Dev profile), never in code.
- Docker isn't installed on the Mac; the Dockerfile is verified by CI and Railway only.
- No production environment yet; it comes later on `main`.

## Code conventions
- iOS localization: Angular-style `Localization/en.json` and `hr.json`, looked up with `t("key")`. Not Apple String Catalogs. Every user-facing string goes in both files.
- Backend: Controllers → Services → AppDbContext; DTO records out; options classes in `Common/`; outside services behind an interface in `Interfaces/` with a Fake/Logging fallback when unconfigured (chosen in `Program.cs`); an EF migration for every schema change.
- Feature folders only organize files; namespaces stay flat (`BrmBrm.Services`, `BrmBrm.DTOs`, ...).
- Run `dotnet test` (backend) and build/test the iOS app in the Simulator before opening a PR.

## Product rules
- Ride types: **Joyride** (car €/h × duration) and **Destination ride** (car €/km × Apple Maps driving distance pickup → destination, computed by the backend; length = travel time rounded up to 30 min). The rider sees the full price before requesting.
- Payment: card / Apple Pay authorized at booking, captured when the driver confirms.
- Cancellation: a rider gets a full refund until 12h before the start. Later: no refund, and the money is split as for a completed ride. A driver cancelling always means a full refund. The rule is shown before the rider requests.
- Payouts: Stripe Connect, separate charges and transfers, driver accounts created with Accounts v2 (recipient, Express dashboard). BrmBrm keeps 15%; the driver's share is transferred 15 min after the ride completes, never before its booked end.
- Apple Pay is in Stripe test mode only (merchant `merchant.org.joyridr`); live Stripe needs its own Apple Pay certificate.
- Domain: brmbrmapp.com (website, legal pages, email sender), on Cloudflare. The site is in `website/`; its legal and support pages must match the app's behaviour.

## Naming
- The app is **BrmBrm** (renamed from JOYRIDR in December 2026). Use "BrmBrm" in text and "BRMBRM" for the wordmark.
- Some identifiers deliberately keep the old name (bundle id, Apple Pay merchant, keychain service, JWT issuer/audience, `JoyRider`/`JoyDriver` role values, `joy_*` tables, `@joyridr.dev` demo accounts); see "The rename from JOYRIDR to BrmBrm" in `docs/technical.md`. Don't rename those.
- The domain is `brmbrmapp.com`; it replaces `joyridr.org`.
