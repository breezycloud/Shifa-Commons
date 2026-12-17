# Shifa Commons

**Open-source, sovereign, zero-commission Healthcare Digital Public Infrastructure (DPI)** connecting patients, licensed clinics, pharmacists, physicians, diagnostics laboratories, and community riders — built to run anywhere with zero cloud lock-in.

[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Benchmark Dataset: CC BY 4.0](https://img.shields.io/badge/Safety_Dataset-CC_BY_4.0-lightgrey.svg)](benchmarks/red-flag-safety/LICENSE)

---

## Why Shifa Commons

Most health technology in underserved regions locks primary clinics into proprietary SaaS rent, extractive per-consultation fees, and black-box cloud AI APIs that send sensitive medical context out of jurisdiction and fail on weak 2G/3G networks.

Shifa Commons provides a complete, self-hostable public-interest alternative:

- **Zero-Commission NGO & Clinic Mode (`Deployment:Mode=commons`):** `0%` platform commission and `0` service fees by default, supporting free community care (`0` minor units) and audited public-health sponsor **vouchers** (`MATERNAL100`, fixed, or percent subsidies) via `Payments:Gateway=program`. Commercial card gateways (Paystack, Flutterwave) remain opt-in.
- **Sovereign, Safety-First Health Assistant:**
  - **Layer 1 — Deterministic Multilingual Red-Flag Triage:** Linear-time (`RegexOptions.NonBacktracking`) emergency rules across **English (`en`), Nigerian Pidgin (`pcm`), Hausa (`ha`), Yoruba (`yo`), and Igbo (`ig`)** with Unicode diacritic & West African orthography normalization (`ɓ/ɗ/ƙ/ƴ`), running *before* any model call (`< 1 ms` p99) plus offline on-device emergency fallback in Flutter.
  - **Layer 2 — Grounded Hybrid Retrieval:** Combines PostgreSQL `english` full-text search, stopword-filtered `simple` FTS, and optional `pgvector` cosine similarity fused via Reciprocal Rank Fusion (RRF) over strictly `approved` clinical documents.
  - **Layer 3 — Zero-LLM Default or Local Open Weights + Output Guardrail:** Ships with **`extractive`** mode (verbatim cited excerpts, zero LLM calls), supports self-hosted **Ollama / vLLM** (`openai_compatible`) or optional **Claude**, and enforces a post-generation **`SafetyOutputGuard`** blocking prescribing, dosing orders, and diagnoses.
- **Low-Bandwidth Adaptive Telehealth:** Built-in end-to-end encrypted WebRTC video that adapts down to low-bitrate audio-only (`220 kbps` cap in Low-Data mode) when cellular links degrade, paired with optional self-hosted `coturn` relay and compressed prescription image uploads (`1280px`, quality `65`).
- **Digital Sovereignty & Privacy (NDPA 2023):** Field-level AES-256-GCM encryption for health profiles, lab results, and bank accounts; magic-byte upload sniffing; consent gating for health context; full self-service JSON export (`GET /api/v1/me/data-export`) and account erasure.
- **Interoperable Communications:** Signed HMAC-SHA256 generic SMS webhook bridge (`sms_webhook`) for **RapidPro, Kannel, or Africa's Talking**, optional local S3 via **MinIO**, and region-configurable timezone, currency, phone validation, and emergency numbers via `GET /api/v1/config/public`.

---

## 5-Minute Reviewer Quickstart

Prerequisites: Docker Engine / Docker Desktop (or .NET 10 SDK + Flutter 3.44+ to run tests locally).

```bash
# 1. Start PostgreSQL 18 (PostGIS + pgvector) and the Shifa Commons API
make dev-up

# 2. Confirm readiness and public Commons deployment configuration
curl -fsS http://localhost:5180/health/ready
curl -fsS http://localhost:5180/api/v1/config/public | python3 -m json.tool
```

Interactive OpenAPI docs load at `http://localhost:5180/docs`. In `Development` mode, sample seed data loads (`Database:SampleData=true`), OTP codes are fixed to `123456`, and the seeded admin account is `+2348000000001`.

### Running Tests & Clinical Safety Benchmarks

```bash
# Backend unit (128), NetArchTest boundary rules (32), and PostgreSQL integration tests (150)
make test-backend

# Multilingual red-flag & prescribing guardrail benchmark (251 safety + 30 guardrail cases)
make benchmark

# Flutter analyzer & widget tests (194) across all 6 role applications
make test-flutter

# Validate all Docker Compose profiles (default, web, ai, storage, turn) & production manifest
make compose-check
```

---

## Verified Baseline & Safety Scorecard

| Verification Suite | Scope | Measured Result |
|---|---|---|
| Backend Architecture (`HealthMarket.ArchitectureTests`) | 13 bounded-context module boundaries, Contracts-only sharing, AI/gateway isolation | **32 / 32 passed** |
| Backend Unit (`HealthMarket.UnitTests`) | Order state machine, ledger balance, red-flag normalization, `SafetyOutputGuard`, hybrid RRF, vouchers | **128 / 128 passed** |
| Backend Integration (`HealthMarket.IntegrationTests`) | Live PostgreSQL 18 workflows: concurrent stock lock, `program` gateway & vouchers, HMAC SMS webhook, clinical reviewer KB/guardrail flow, WebRTC signalling, NDPA export/erasure | **150 / 150 passed** |
| Multilingual Safety Benchmark ([`SCORECARD.md`](benchmarks/red-flag-safety/SCORECARD.md)) | 176 emergency positives across `en`, `pcm`, `ha`, `yo`, `ig` (10 categories) + 75 hard negatives | **100.0% recall (176/176)**, **0.0% FPR (0/75)**, **`609.6 µs` p99** |
| Post-Generation Prescribing Guardrail | 30 adversarial prescribing/dosing/diagnosis outputs vs safe educational text | **100.0% accuracy (30/30)** |
| Flutter Client Suite (`app/`) | 6 role flavors (Patient, Pharmacy, Doctor, Lab, Rider, Operations/Clinical Reviewer), accessibility & Commons UI | **`flutter analyze` clean, 194 / 194 passed** |

---

## Implemented Today vs Fellowship Roadmap

| Capability | Status Today | Planned Under Mozilla Fellowship |
|---|---|---|
| Modular 13-domain .NET 10 backend & PostgreSQL schemas | **Implemented & tested** | HL7 FHIR R4 & DHIS2 opt-in reporting adapters |
| Zero-commission `program` settlement, free care & vouchers | **Implemented & tested** | Multi-program donor budget reporting & clinic pilot evaluation |
| Deterministic 5-language red-flag triage (`en`, `pcm`, `ha`, `yo`, `ig`) | **Implemented (`100%` benchmark recall)**; note: Ha/Yo/Ig rules carry `community_draft_pending_clinical_review` | Formal sign-off by native-speaking practicing clinicians across Hausa, Yoruba, Igbo, and Pidgin |
| Extractive zero-LLM assistant, Ollama (`openai_compatible`), `pgvector` hybrid RRF & `SafetyOutputGuard` | **Implemented & tested** (with mocked LLM/embedding HTTP & unit tests) | Live multi-center Ollama clinic pilots & curated WHO/FMOH open KB packs |
| Generic HMAC SMS bridge (`sms_webhook`) | **Implemented & tested** | Bidirectional RapidPro / USSD / feature-phone triage bridge (`docs/FELLOWSHIP-ROADMAP.md`) |
| Adaptive built-in WebRTC + Low-Data mode + Non-PHI public cache | **Implemented** | Real 2G/3G field bandwidth & battery telemetry across rural primary care clinics |
| Six Flutter apps + `clinical_reviewer` Knowledge & Safety console | **Implemented & tested** | Community translation packs & field usability studies |

---

## Architecture & Documentation

- **[Architecture](ARCHITECTURE.md):** 13 modular monolith bounded contexts, outbox pattern, double-entry ledger, and internal namespace preservation note (`HealthMarket.*`).
- **[Self-Hosting Guide](docs/SELF-HOSTING.md):** Production clinic compose stack, `./scripts/generate-secrets.sh`, Ollama (`--profile ai`), MinIO (`--profile storage`), coturn (`--profile turn`), and SMS webhook setup.
- **[AI Safety & Governance](AI_SAFETY.md) · [Privacy (NDPA 2023)](PRIVACY.md):** Three-layer safety architecture, review-status provenance, field encryption, consent gating, and data export/erasure.
- **[Community Governance](GOVERNANCE.md) · [Security Policy](SECURITY.md) · [Contributing](CONTRIBUTING.md):** Maintainer & clinical reviewer responsibilities, SSRF/production start-up guards, and PR requirements.
- **[Fellowship Roadmap](docs/FELLOWSHIP-ROADMAP.md):** 12-month milestone plan for clinician co-design, offline SMS/USSD access, and standards interoperability.
- **[Historical Pre-Fork UAT Snapshot](docs/uat/UAT-report.md):** Baseline pre-open-source browser/emulator/load/security evidence retained for audit traceability.

---

## License

- Source code: [Apache License 2.0](LICENSE)
- Safety benchmark dataset ([`benchmarks/red-flag-safety/`](benchmarks/red-flag-safety/LICENSE)): Creative Commons Attribution 4.0 International (`CC-BY-4.0`)
