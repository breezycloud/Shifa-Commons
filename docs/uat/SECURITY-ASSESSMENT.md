# Security assessment: Kora

4 November 2026. **This is not an independent penetration test.** It was done by the same assistant that wrote much of the code, so it checks what we know to look for and can share our blind spots. It is meant to make an independent test faster and cheaper, not to replace it. Before launch, a qualified outside tester should repeat it, and the topics under "For the independent tester" below are where to point them.

## What was done

| Check | How | Result |
|---|---|---|
| Authentication and roles on every route | `docs/uat/security_check.py` reads the API's own OpenAPI document and calls all 168 operations with no token, then every admin, partner and rider route as a plain customer. New endpoints are covered without editing the script | no route answers without a token; a customer is refused on every privileged route |
| Token handling | forged `alg=none` token, edited claims, a token signed with a guessed key, short lifetime, personal data in the token, refresh-token theft | all refused; access tokens last 15 minutes; replaying a used refresh token kills the whole session |
| One-time codes | repeated wrong codes, malformed numbers | brute force blocked after a few attempts; per-number and per-IP limits |
| Access to other people's data | another customer deleting my address or dependant, mass-assignment of `roles` in a profile update, reusing my idempotency key | all refused; extra fields ignored; idempotency keys are per user |
| Uploads | a Windows program renamed `.pdf`, an SVG with script, a 12 MB file, a 6 MB JSON body | all refused; file content is checked, not the name |
| Injection and error leakage | SQL, template, path and script probes in search and admin queries; malformed JSON | never a 500, no stack traces or database messages |
| Payments | unsigned webhook, webhook signed with the wrong key | both refused |
| Transport and headers | CORS with an unknown origin, wildcard origins, `TRACE`, server banners, HSTS | no wildcard, no banners, `nosniff`; HSTS and TLS-behind-proxy handling are on outside development |
| Dependencies | `dotnet list package --vulnerable --include-transitive` | no known vulnerable or deprecated packages |
| Secrets | search of the project for Paystack, AWS, Google and private-key patterns | none in project files; the local `.env.development` and `.secrets/` are owner-only and kept out of version control |
| Production hardening | read the startup code | API docs and fake-payment endpoints are development-only; startup refuses development settings in production |

Result: **31 of 31 automated checks pass**, plus the access-control checks in the API journeys (19) and the integration tests.

## Findings

| # | Severity | Finding | Status |
|---|---|---|---|
| S1 | Medium | `POST /auth/token/refresh` and `POST /auth/logout` with an empty or missing token returned a **500** to anyone, signed in or not | **Fixed**: a validator returns 400; regression test |
| S2 | Medium | The anonymous read limit (one bucket per IP, 1 request/second) would have throttled real users behind carrier NAT, and offered no protection against a determined client either | **Fixed**: per-user buckets for signed-in people, a larger per-IP bucket for anonymous reads |
| S3 | Medium | The database connection pool could be exhausted by ordinary load, failing requests with a 500 | **Fixed** (see `LOAD-TEST.md`): capped pool, `503` with `Retry-After` |
| S4 | Info | An access token issued before a suspension or account deletion works for up to 15 minutes. Sign-in and refresh are blocked immediately | Documented behaviour; accept, or check status per request |
| S5 | Info | The Paystack test keys and the Firebase service-account key were pasted into a chat session, so they exist in that conversation's history | **Rotate every key before going live**; production keys must go straight into the host's secret store |
| S6 | Info | Anonymous requests that send the wrong content type to an upload route get `415` before the authentication check. It exposes nothing (a correct anonymous upload gets `401`) | Accepted |

## For the independent tester

Points a human should look at that scripts do not reach well:

1. **Business-logic abuse around money:** refund and cancellation races, double-spending a payment across the order/consult/lab kinds, reconciliation edge cases, commission rules, and rider payout reversal.
2. **Authorization by relationship, not by role:** a pharmacist of one pharmacy acting on another's orders or prescriptions, doctors and lab staff across tenants, dependants and their data in exports.
3. **The assistant:** prompt injection through user messages and uploaded knowledge documents, emergency-detection evasion, and what the assistant may say about other people's data.
4. **File storage:** encrypted prescription and lab-result files, signed access, and what survives account erasure.
5. **The mobile apps and web builds:** certificate pinning decision, local token storage, deep links when added, and Content-Security-Policy and framing headers on whatever hosts the web builds.
6. **Infrastructure:** TLS configuration, the load balancer's forwarded-header trust list, backups and key escrow, PostgreSQL network exposure, and the Redis backplane.
7. **Privacy law review:** retention periods, cross-border transfers to Paystack, Termii, Daily, Firebase and Anthropic, and the data-processing agreements (NDPA 2023).

## How to re-run

```bash
# a scratch API with the fake gateway (see docs/uat/README.md), then:
API=http://localhost:5181 python3 docs/uat/security_check.py
```

Results are saved to `docs/uat/security-results.json`.
