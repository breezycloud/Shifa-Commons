# Security Policy — Shifa Commons

## Supported Versions

Security updates are applied to the `main` branch.

## Reporting a Vulnerability

**Do not open public GitHub issues for suspected security vulnerabilities.**

Please report security issues privately to the maintainers using GitHub Security Advisories (*Security → Advisories → Report a vulnerability*) or via the maintainer contact published in the repository profile. Include reproduction steps, affected component/endpoint, and impact assessment.

We aim to acknowledge reports within **72 hours** and publish coordinated fixes with credit (unless anonymity is requested).

## Security Controls Built into Shifa Commons

1. **Production Start-up Guards (`HealthMarket.Api/ProductionGuards.cs`):** Refuses to boot in `ASPNETCORE_ENVIRONMENT=Production` if development OTP bypasses (`Identity:DevFixedCode`), `Deployment:DemoMode=true`, `Database:SampleData=true`, `Payments:Gateway=fake`, `Notifications:SmsProvider=log`, missing DB connection strings, or `program` gateway in `marketplace` mode are present.
2. **SSRF & Endpoint Safety Policy (`IntegrationAdmin.IsSafeEndpointUrl`):** Webhook SMS (`sms_webhook`) and OpenAI-compatible AI (`openai_compatible`) URLs enforce `https://`, block cloud metadata IPs (`169.254.169.254`, `100.100.100.200`), and permit internal `http://` (e.g. `http://ollama:11434/v1`) **only** when `allowInsecureLocal=true` is explicitly opted in for loopback, single-label Docker hostnames, or RFC1918 ranges.
3. **Signed Webhooks:** Payment webhooks require provider signatures (`x-paystack-signature` HMAC-SHA512 / Flutterwave `verif-hash`) and outbound SMS webhooks (`WebhookSmsSender`) sign payloads with HMAC-SHA256 (`X-Shifa-Signature`).
4. **Magic-Byte Upload Verification (`FileSniffer`):** Uploads are verified by file header bytes regardless of client `Content-Type`, then encrypted cleanly before storage.
5. **Authentication & Authorization:** Short-lived JWTs (15 min), rotating refresh tokens with reuse/theft revocation, immediate staff suspension checks, per-IP/user rate limits, and idempotency keys on financial mutations.
6. **Dependency Auditing:** NuGetAudit (`WarningsAsErrors` in `Directory.Build.props`) blocks builds with known high/critical vulnerable .NET packages.

See [`docs/uat/SECURITY-ASSESSMENT.md`](docs/uat/SECURITY-ASSESSMENT.md) for automated OWASP/authorization sweep details.
