# HealthMarket API

Backend for the healthcare marketplace & pharmacy platform (Abuja launch). .NET 10 Minimal APIs,
Dapper, PostgreSQL 18 + PostGIS (+ pgvector for the AI assistant). Design rationale:
[`../docs/SYSTEM_BLUEPRINT.md`](../docs/SYSTEM_BLUEPRINT.md).

> Brand is a placeholder. Code uses the neutral name `HealthMarket`; the customer-facing name is
> configuration (`Identity:BrandName`, `Notifications:BrandName`).

## Run it

**With Docker** (PostgreSQL + PostGIS + pgvector and the API):

```bash
docker compose up --build
```

**Against a local PostgreSQL 18 with PostGIS** (pgvector optional):

```bash
ConnectionStrings__Main="Host=localhost;Database=healthmarket_dev;Username=$USER" dotnet run --project src/HealthMarket.Api --launch-profile http
```

In Development the API migrates the database and loads fictional Abuja sample data on startup.
Then open **http://localhost:5180/docs** for the interactive API reference.

Development shortcuts (never active outside `Development`/`Testing`):

| What | How |
|---|---|
| Sign in | `POST /api/v1/auth/otp/request` any Nigerian mobile, then verify with code **123456**. SMS goes to the log. |
| Admin | `+2348000000001` |
| Owner and pharmacist at *Wuse Care Pharmacy* | `+2348000000002` |
| Owners of the other sample pharmacies | `+2348000000102` … `+2348000000105` |
| Doctors *Dr. Dev One / Two / Three* (Mon–Sat 08:00–17:00) | `+2348000000011`, `+2348000000012`, `+2348000000013` |
| Lab scientist at *Sample Diagnostics Wuse* | `+2348000000021` |
| Pay for an order | `POST /api/v1/orders/{id}/pay`, then `POST` the returned `authorizationUrl` (fake gateway) |

Failed deliveries: a rider reports one (`POST /api/v1/rider/jobs/{id}/fail`) and the order becomes
`delivery_failed`, waiting for the package to come back. The pharmacy confirms that with
`POST /api/v1/partner/orders/{id}/returned`. The customer either sends it again
(`POST /api/v1/orders/{id}/retry-delivery`, optionally to a corrected address in the delivery area, at no
extra fee), which reopens the same delivery job once the package is back, or cancels
(`POST /api/v1/orders/{id}/cancel`) for a full refund including delivery. Stock returns to the shelf when
the pharmacy receives the package. Failed deliveries the customer does not answer within
`Orders:FailedDeliveryReplyHours` (default 48) are cancelled automatically with the same full refund.

Run migrations on their own (production does this in the deploy pipeline, not on startup):

```bash
dotnet run --project src/HealthMarket.Migrations -- "Host=...;Database=...;Username=...;Password=..."
```

## Test it

```bash
dotnet test
```

| Suite | What it proves |
|---|---|
| `UnitTests` (55) | Order state machine, kobo rounding for service fee and commission, balanced ledger postings and refund reversal, prescription validity, upload type sniffing, emergency red-flag detection (English + Pidgin), Paystack webhook signatures, WAT→UTC time handling, refill price ceiling |
| `ArchitectureTests` (30) | No module references another module; contracts and building blocks stay dependency-free |
| `IntegrationTests` (22) | Real API on a throwaway PostgreSQL database: typo-tolerant geo search, idempotent order creation, payment → outbox → `placed`, ledger balances, **8 concurrent buyers for the last unit → exactly 1 succeeds**, Rx-only blocking, pharmacist permissions, reject → restock + refund, database-enforced no double-booking of doctors, refresh-token theft detection, OTP lockout. **Clinical and platform:** consult booking → payment → chat → e-prescription → order; early cancellation refund with ledger reversal; lab booking → encrypted result visible only to the patient; bank mandate; reconciliation; data export and erasure; failing handler retried alone; knowledge base draft vs approved. **Refills:** due plan is ordered, charged once and rescheduled; card saved only with consent and encrypted; declined card retried on later days → held → recovers; price rise beyond the limit holds without ordering; invalid prescription holds before ordering; removed card holds and cancels |

Integration tests use `HM_TEST_PG` (default: local socket as the current user) and skip if no server is reachable.

## Layout

```
src/
  HealthMarket.Api/            Host: composition, auth, rate limits, OpenAPI, health checks
  HealthMarket.BuildingBlocks/ Dapper/Npgsql setup, Result/Error, JWT, outbox, idempotency, audit, encrypted file store
  HealthMarket.Contracts/      Integration events + cross-module interfaces (the only thing modules share)
  HealthMarket.Migrations/     DbUp runner + SQL: Schema/ (once), Seed/ (dev only), Always/ (idempotent upkeep)
  Modules/                     Modular monolith bounded contexts:
    Identity  Catalogue  Pharmacy  Orders  Payments  Prescriptions  Delivery
    Refills   Assistant  Consultations  Labs  Notifications  Admin
tests/  UnitTests  ArchitectureTests  IntegrationTests
docker/ postgres.Dockerfile (PostGIS + pgvector)  api.Dockerfile
```

## Rules this codebase keeps

1. **Module boundaries.** A module writes only to its own schema. It talks to other modules through
   `HealthMarket.Contracts`: in-process interfaces for synchronous questions, outbox events for
   everything else. Enforced by `ArchitectureTests`.
2. **Read models may join across schemas (ADR-002).** Search, partner queues and admin metrics read
   other schemas in a single query for speed. They never write there.
3. **Money is `bigint` kobo.** No floats, no decimals for amounts. Rounding is half-up and unit tested.
4. **Every state change that others care about emits an event in the same transaction** (`IOutbox`).
   Handlers must be idempotent: delivery is at-least-once.
5. **Never trust the client for prices, amounts or file types.** Prices come from listings, payment
   amounts are re-verified with the gateway, uploads are sniffed by magic bytes.
6. **Concurrency is handled in SQL**: conditional `UPDATE ... WHERE stock_qty >= @qty`, `FOR UPDATE SKIP LOCKED`
   for workers, an exclusion constraint for doctor bookings, unique keys for webhook and refund dedupe.
7. **Every query has an index.** Partial and covering indexes are declared next to each table in the migration that creates it.
8. **Times are UTC in storage, WAT (Africa/Lagos) for calendar dates.** Incoming JSON timestamps are normalised to UTC.

## Recurring refills

```
T-3  RefillScheduler  prescription check → SMS "refill on Thu, skip or change in the app"
T-0  RefillCharger    every 15 min, one plan at a time:
       lease refills.run(plan_id, run_on)          ← never two workers, never two charges
       prescription valid?          no → HOLD prescription_invalid
       place order at today's price (attempt_id = order id; resumable)
         price > last + allowed %?  → HOLD price_increase (nothing ordered)
         out of stock               → retry next day
       charge saved card / mandate (Paystack charge_authorization)
         success → plan moves to run_on + interval, SMS receipt
         pending → wait for webhook (OrderPaid completes the run)
         declined → cancel order, release stock, retry next day; 3rd failure → HOLD payment_failed
         card removed → HOLD payment_method_unavailable
Patient: POST /refill-plans/{id}/resume (accepts new price), PUT /{id}/payment-method, /skip, /pause, GET /{id}/runs
```

Cards are saved only when the customer ticks "save card" at checkout (`POST /orders/{id}/pay {"saveCard": true}`).
The authorization code is AES-256-GCM encrypted (`Encryption:FieldKey`) and de-duplicated by a keyed fingerprint.
Tunables live under `Refills` in appsettings.

## Status

All core modules are implemented and verified by automated unit, architecture, and integration tests. Production configuration and operator governance decisions are documented in [`docs/PRODUCTION.md`](docs/PRODUCTION.md).

| Area | What exists |
|---|---|
| Identity | Phone OTP, rotating refresh tokens with theft detection, profiles, addresses, dependants, consent history, **encrypted health profile**, partner staff roles bound per pharmacy, admin user tools, **NDPA data export and account erasure** (each module exports/erases its own data) |
| Catalogue | Typo-tolerant geo search, offers per pharmacy |
| Pharmacy | Onboarding and verification, listings (bulk), owner-managed staff, ratings |
| Orders | State machine, atomic stock, idempotent creation, payment expiry, delivery confirm, disputes with admin resolution and refund, ratings, 48 h auto-complete |
| Payments | One flow for orders, consults and lab bookings; **zero-commission NGO `program` gateway & sponsor vouchers**, plus optional Paystack/Flutterwave split payments, signed webhook inbox, double-entry ledger, full/partial refunds, **saved cards and bank direct-debit mandates**, daily **reconciliation**, vendor statements and partner earnings |
| Prescriptions | Upload (encrypted, type-sniffed), pharmacist review, e-prescriptions from doctors, validity and fill counting |
| Refills | T-3 reminders, T-0 automatic charging with retries, holds and price ceiling |
| Delivery | Fee bands, rider registry, jobs, handover code, **live tracking over SignalR**, push alerts to nearby free riders when a job opens (`DeliveryJobOffered`, push only), **rider pay**: earnings per delivery and failed trip, payouts sent through Paystack and mirrored in the ledger (`rider:{id}:payable`) only after Paystack confirms them |
| Consultations | Doctor onboarding and MDCN verification, `GET /partner/doctors/mine`, availability, booking holds, payment, chat (REST + SignalR), **Daily video rooms**, notes, e-prescribing, cancellation policy, reminders |
| Labs | Lab onboarding, `GET /partner/labs/mine`, catalogue (`GET /partner/labs/{id}/tests` includes tests switched off), home collection, workflow, encrypted result files, results notification |
| Assistant | Deterministic multilingual emergency detection (50 rules across `en`, `pcm`, `ha`, `yo`, `ig`) before any AI; **zero-LLM Extractive KB engine, OpenAI-compatible open-weight LLM (Ollama/vLLM), or optional Claude**, hybrid RAG (`english` + `simple` FTS + optional `pgvector` RRF), post-generation `SafetyOutputGuard`, citations, daily cap, feedback and clinical review queue |
| Notifications | Generic **signed webhook SMS bridge (`sms_webhook`)** or Termii SMS, optional FCM push (`none` in minimal Commons setup), device registration |
| Admin | Today's metrics and queue counts, order search by reference (`#` + last 6 hex of the id, `OrderReference.Of`) or phone, a cross-module order view (timeline with actors, delivery, payments, refunds, dispute), approval queues with verification details, role grant and removal (no self-demotion), vendor lists for statements (finance) |
| Platform | Outbox with per-handler retry tracking, idempotency, audit log, partition upkeep and retention, production start-up guards, security headers, JSON logs |

### Built against the providers' published documentation

- Paystack field names and endpoints: Paystack's official OpenAPI spec (`PaystackOSS/openapi`) and sample webhook payloads (`PaystackOSS/doc-code-snippets`).
- Termii `/api/sms/send`, Daily rooms and meeting tokens, FCM HTTP v1 and Google service-account OAuth: each provider's reference pages.
- Anthropic: the official C# SDK, with a unit test that captures the exact wire request.

**Not yet exercised against the live providers.** No credentials were available, so the HTTP calls to Paystack, Termii, FCM, Daily and Anthropic have been verified against their documentation and (for Anthropic) the SDK's wire format, but not by a live call. Before launch, run the end-to-end checks in `docs/PRODUCTION.md` with test keys: one payment with split, one refund, one mandate, one SMS, one push, one video room, one assistant answer.

### Known limits (deliberate, with the reason)

- Delivery distance is straight-line × 1.3, not road routing (needs a routing provider and budget).
- The assistant retrieves with full-text search, not embeddings (no second vendor; works on any PostgreSQL). Move to pgvector if paraphrase recall proves weak in review.
- Lab results are file uploads, not structured values.
- A 3PL delivery partner is not integrated (none named); in-house riders only.
- Rider and consult live channels are SignalR; polling endpoints exist for clients that cannot hold a socket.
- Not implemented: WhatsApp (decided out of scope), HMO/insurance, loyalty, wallet.
