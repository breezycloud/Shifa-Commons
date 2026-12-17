# Deployment & Launch Checklist

What is built and tested is summarised in `docs/uat/UAT-report.md` (alongside [`docs/SELF-HOSTING.md`](SELF-HOSTING.md) for zero-commission NGO/clinic deployments). This checklist tracks what a deploying organization must provision or confirm for production operations.

## Start now: long lead time

| # | What | Owner | Done when |
|---|---|---|---|
| 1 | **Payment gateway choice (`program` vs card processors).** Zero-commission NGO/public-health deployments use `Payments__Gateway=program` with sponsor vouchers and require no external keys. Card-processor deployments require business verification on Paystack (for Transfers/Subaccounts) or Flutterwave. | Operator | Choice verified in console or staging |
| 1b | **Flutterwave (optional second provider).** Give us your Flutterwave test keys to run the sandbox check (one payment, one refund, one test payout with a `_PMCK` reference), then in production the platform admin enters the keys in the console (Payments → Provider → API keys), the webhook secret hash is entered there and on the Flutterwave dashboard, whitelist the server IPs, enable Transfers via API and (if you want refills without customer authentication) NOAUTH. The platform admin then switches providers in the console | you | Sandbox check passed; webhook shows in Payments → Webhooks |
| 2 | **SMS / AI / Push configuration**: configure an SMS webhook (`sms_webhook`) or Termii, choose assistant mode (`extractive`, local Ollama `openai_compatible`, or `claude`), and optionally configure FCM push. | Operator | Each active channel verified with a live test |
| 2a | **Video service**: choose Built-in WebRTC (default) or Daily (Integrations → Video consults). For built-in on mobile networks, enable the `turn` compose profile (`coturn`) and test calls across target mobile carriers. See `docs/video/BUILT-IN.md` | Operator | Patient and clinician complete a call on target mobile networks |
| 3 | **Mobile packaging (if shipping Android/iOS binaries)**: configure bundle IDs, signing keys, and deep link domains so `Payments__ReturnAppUrl` opens the native app | Operator | Android/iOS builds verified on physical devices |

## Before real customers

| # | What | Who | Done when |
|---|---|---|---|
| 4 | **Independent penetration test.** Review `docs/uat/SECURITY-ASSESSMENT.md` and run an external security assessment before live patient onboarding | Operator | Report reviewed and findings resolved |
| 5 | **Load test on separate hosts**: benchmark API and PostgreSQL independently (`docs/uat/LOAD-TEST.md`) under expected concurrency | Operator | Latency targets met; connection pool sized (`replicas x MaxPoolSize + 10 < max_connections`) |
| 6 | **Privacy & clinical governance** (`PRIVACY.md`, `AI_SAFETY.md`): designate Data Protection Officer (NDPA 2023), approve starter KB documents via `clinical_reviewer`, confirm zero commission in Commons mode (`Deployment__Mode=commons`) or set `payments.commission_rule` rates | Operator | Privacy notice published; approved clinical guides active |
| 7 | **Secret hygiene**: run `./scripts/generate-secrets.sh` cleanly on the host and store production keys in an encrypted secret store (never `.env.development` or git) | Operator | All development keys rotated |
| 8 | **Production infrastructure**: PostgreSQL 18 with PostGIS/pgvector and PITR backups, object storage (`minio` profile or S3) or encrypted persistent volume, HTTPS/TLS reverse proxy, `backend/docs/PRODUCTION.md` verified | Operator | Health checks and backups verified |

## Pilot

| # | What | Done when |
|---|---|---|
| 9 | **Closed pilot in Abuja**: 3 to 5 pharmacies, 1 lab, 1 doctor, 5 to 10 riders, real documents, the real file picker, real money at small amounts | A week of orders with no unexplained money, every payout reconciled |
| 10 | **Watch list**: approved vendors with no payout account (their money is held by Shifa), riders whose bank name needs accepting, failed events at `/admin/events/failed`, failed webhooks, reconciliation issues | Empty each morning |

## Known limits that are decisions, not bugs

- A pharmacy that also runs a lab applies twice, once in each app.
- A licence number of a turned-down applicant stays taken (an admin can reopen the application instead).
- A patient's access token lapses within 15 minutes of suspension; for riders, staff, doctors and admins it stops within 30 seconds.
- Text messages for a person who turns them off are not sent, except sign-in codes. Someone who turns both push and texts off will only see updates in the app.
