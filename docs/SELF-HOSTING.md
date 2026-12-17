# Self-Hosting Guide — Shifa Commons

Shifa Commons is designed to run cleanly inside a primary healthcare clinic, NGO server room, health ministry VPC, or single VPS with zero proprietary cloud dependencies.

## 1. Quick Local Stack (Review & Development)

```bash
# 1. Start PostgreSQL 18 (PostGIS + pgvector) + Shifa Commons API
make dev-up

# 2. Verify readiness and public config
curl -fsS http://localhost:5180/health/ready
curl -fsS http://localhost:5180/api/v1/config/public | python3 -m json.tool
```

- OpenAPI & Scalar interactive docs (in `Development` mode): `http://localhost:5180/docs`
- Default `Development` OTP code (`Identity:DevFixedCode`): `123456` (strictly refused in `Production`)
- Seeded sample admin phone (`Database:SampleData=true`): `+2348000000001`

### Optional Compose Profiles

| Flag | Service(s) | Purpose |
|---|---|---|
| `--profile ai` | Ollama (`:11434`) | Run open-weight local LLMs (`llama3.2:3b`, `qwen2.5:7b`, `nomic-embed-text`) with zero data leaving the host |
| `--profile storage` | MinIO (`:9000/:9001`) | Self-hosted S3-compatible object storage for encrypted uploads |
| `--profile turn` | coturn (`:3478`) | WebRTC TURN relay for built-in video calls across mobile carrier NATs |
| `--profile web` | `web-*` (`:8080-:8085`) | Prebuilt nginx web bundles for patient, pharmacy, doctor, lab, rider, and admin portals (run `./app/tool/build_web_all.sh` first) |

## 2. Production Clinic / NGO Stack

```bash
# Generate cryptographically random keys into .env (mode 0600)
./scripts/generate-secrets.sh

# Edit .env to set your deployment region, currency, emergency numbers, and CORS origin
docker compose -f deploy/compose.production.yml up -d
```

To add local Ollama + MinIO + TURN on the same host:
```bash
docker compose -f deploy/compose.production.yml --profile ai --profile storage --profile turn up -d
```

`Production` enforces [`ProductionGuards.Validate`](backend/src/HealthMarket.Api/ProductionGuards.cs) at boot and refuses to start if `Identity:DevFixedCode`, `Deployment:DemoMode=true`, `Database:SampleData=true`, `Payments:Gateway=fake`, or `Notifications:SmsProvider=log` are enabled.

## 3. Commons (Zero-Commission) vs Marketplace Configuration

All regional and economic rules live under `Deployment:*`, `Orders:*`, and `Payments:*` (configured via `.env` or environment variables):

- **`Deployment:Mode=commons` (default):**
  - Charges `0%` vendor commission (`ChargeVendorCommissionInCommons=false`) and `0` service fees (`Orders:ServiceFeeBps=0`).
  - Pairs naturally with **`Payments:Gateway=program`**, enabling zero-cost free care (`0` minor units) and public-health **sponsor vouchers** (`POST /api/v1/admin/vouchers`) with double-entry tracking under `program:subsidy`.
- **Regionalization:** Set `Deployment:RegionName`, `Deployment:TimeZone` (e.g. `Africa/Lagos`, `Africa/Nairobi`), `Deployment:CurrencyCode`, `Deployment:CurrencySymbol`, `Deployment:CurrencyLocale`, `Deployment:DefaultEmergencyNumbers`, and `Deployment:AllowInternationalPhones=true` for deployments outside Nigeria.

## 4. Connecting Sovereign AI (Ollama / vLLM)

1. Start Ollama via `--profile ai` (or point at an internal vLLM/Ollama server) and pull your chat/embedding models:
   ```bash
   docker compose exec ollama ollama pull llama3.2:3b
   docker compose exec ollama ollama pull nomic-embed-text
   ```
2. Set `ASSISTANT_PROVIDER=openai_compatible` and `ASSISTANT_OPENAI_MODEL=llama3.2:3b` (or configure live in **Operations → Integrations**).
3. To enable dense `pgvector` embeddings alongside PostgreSQL FTS in hybrid RAG, also set `Assistant:EmbeddingModel=nomic-embed-text`, then click **Reindex vectors** in **Knowledge & Safety**.

## 5. Connecting an SMS Bridge (RapidPro / Kannel / Africa's Talking)

In `Notifications:SmsProvider=webhook`, configure `Notifications:WebhookUrl` and `Notifications:WebhookSecret` (either via `.env` or **Operations → Integrations → Text messages (Webhook)**). Shifa Commons sends:
- HTTP `POST` with JSON body `{"to": "+234...", "message": "...", "timestamp": "2026-12-17T...Z"}`
- Header `X-Shifa-Signature: sha256=<hmac-sha256-hex>` computed over the raw UTF-8 request body.
