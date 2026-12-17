# Architecture — Shifa Commons

Shifa Commons is structured as a **modular monolith** in .NET 10 paired with PostgreSQL 18 (PostGIS + `pgvector`) and a multi-flavor Flutter client (`Patient`, `Pharmacy`, `Doctor`, `Lab`, `Rider`, and `Operations / Clinical Reviewer`). Every module owns an isolated PostgreSQL schema and communicates strictly through shared contracts and transactional outbox events.

> **Internal Namespace Note:** Internal C# namespaces, `.csproj` assembly names, and `DbUp` migration journal entries intentionally retain the original `HealthMarket.*` identifier prefix (for example `HealthMarket.Api` and `HealthMarket.Modules.*`). Keeping internal identifiers stable preserves schema migration history and clean architecture diffs while all public documentation, API OpenAPI metadata (`Shifa Commons API`), OTEL telemetry (`shifa-commons-api`), Docker Compose services (`shifa-commons`), and end-user apps present **Shifa Commons**.

## 1. Bounded Contexts (13 Modules)

Enforced mechanically on every test run by `HealthMarket.ArchitectureTests`:

1. **`Identity`** (`identity` schema): Phone OTP auth (with configurable international E.164 mode), short-lived JWT + rotating refresh tokens with reuse detection, addresses, dependants, purpose-bound consents, AES-256-GCM encrypted health profiles, platform role management (`admin`, `finance`, `clinical_reviewer`), NDPA 2023 self-service data export and account erasure (`IPersonalData`).
2. **`Catalogue`** (`catalogue` schema): Essential medicine search (fuzzy trigram + geospatial radius query) and nearby approved pharmacies.
3. **`Pharmacy`** (`pharmacy` schema): Facility onboarding/verification, inventory stock, pharmacist prescription review queues, and pharmacy ratings.
4. **`Orders`** (`orders` schema): Order state machine, atomic SQL inventory decrement (`stock_qty >= qty`), idempotent order creation, dispute handling, delivery confirmations, and configurable `Orders:ServiceFeeBps` (`0` default in Commons mode).
5. **`Payments`** (`payments` schema): Single checkout orchestration (`orders`, `consults`, `labs`) backed by a double-entry integer ledger (`payments.ledger_entry`), idempotent webhook inbox, full/partial refunds, daily reconciliation, and **three runtime gateway modes**:
   - `program` (`ProgramGateway`, default): Zero-commission NGO/public-health settlement supporting 0-minor-unit free care and sponsor subsidy vouchers (`payments.program_voucher`, `payments.voucher_redemption`) debited to `program:subsidy`.
   - `paystack` & `flutterwave`: Optional commercial payment gateways configured dynamically via the console (`Encryption:FieldKey` encrypted).
6. **`Prescriptions`** (`rx` schema): Magic-byte sniffed, encrypted prescription uploads (`FileSniffer` + `ISecureFileStore`), pharmacist review, doctor e-prescriptions, validity and refill fill tracking.
7. **`Delivery`** (`delivery` schema): Distance-band dispatch, atomic job acceptance, SignalR live tracking (`/hubs/tracking`), handover codes, rider earnings (`rider:{id}:payable`), and payout reconciliation.
8. **`Refills`** (`refills` schema): Background worker scheduling T-3 reminders and T-0 recurring subscription fills with price-ceiling protection.
9. **`Assistant`** (`assistant` schema): Three-layer clinical guidance pipeline:
   - Deterministic multilingual emergency detector (`RedFlags.cs` + embedded `RedFlagCatalog.json`, `RegexOptions.NonBacktracking`).
   - Hybrid knowledge retrieval combining `english` FTS, stopword-filtered `simple` FTS, and optional `pgvector` embeddings fused via RRF over strictly `approved` `assistant.kb_document` sections.
   - Configurable engines (`extractive` default zero-LLM, `openai_compatible` for Ollama/vLLM, `claude`, or `disabled`) gated by `SafetyOutputGuard` and audited in `/admin/assistant/review`.
10. **`Consultations`** (`consult` schema): Doctor verification, exclusion-constraint slot booking, encrypted clinical notes, SignalR chat + WebRTC signalling (`/hubs/consult`), and built-in adaptive WebRTC (`VideoProviders.BuiltIn`, default) or optional Daily rooms.
11. **`Labs`** (`lab` schema): Diagnostic test catalog, home collection booking, specimen tracking, and encrypted result reports.
12. **`Notifications`** (`notify` schema): User notification preferences (`all`, `important`, `off`), signed HMAC-SHA256 generic webhook SMS bridge (`WebhookSmsSender` / `sms_webhook`), optional Termii SMS, and optional FCM push (`none` by default).
13. **`Admin`** (`platform` & cross-schema read models): Read-only operational metrics, cross-module order timeline view, approval workflows, failed event retries, and audit logs (`platform.audit_log`).

## 2. Core Architectural Invariants

- **Strict Module Isolation:** Modules cannot reference each other's assemblies; cross-module synchronous lookups use `HealthMarket.Contracts`, and cross-module writes flow through `IOutbox` events dispatched transactionally with domain state changes.
- **No Unisolated AI or Payment SDK Leakage:** `ArchitectureTests` enforce that AI provider SDKs/HTTP calls exist strictly inside `Assistant`, and payment provider SDKs/gateways exist strictly inside `Payments`.
- **Deployment Profiles via Configuration:** Regional identity (`DeploymentOptions` — timezone, currency symbol/locale, emergency numbers, phone format rules, `Mode=commons|marketplace`, `DemoMode`) is exposed publicly via output-cached `GET /api/v1/config/public` so all six Flutter apps adapt without code forks.
- **Fail-Safe Production Boots:** `ProductionGuards.Validate` checks environment invariants before accepting traffic in `Production`.
