# Clinical & AI Safety Architecture — Shifa Commons

Shifa Commons is built around a non-negotiable patient-safety premise: **generative AI is optional, never authoritative, and never the first line of defense in an emergency.**

## 1. Three-Layer Safety Architecture

```
Patient message (en / pcm / ha / yo / ig)
   │
   ▼
[Layer 1: Deterministic Red-Flag Detector] ── match ─▶ Immediate localized emergency advice + emergency numbers (112 / regional)
   │ (RegexOptions.NonBacktracking, < 1 ms p99)        Zero LLM calls. Bypasses daily rate caps.
   │ no match
   ▼
[Layer 2: Grounded Hybrid Retrieval (PG FTS + optional pgvector)]
   │  Only `approved` documents in `assistant.kb_document` (draft/retired excluded).
   │  RRF across `english` FTS, stopword-filtered `simple` FTS, and optional dense vectors.
   ▼
[Layer 3: Configurable Engine + Deterministic SafetyOutputGuard]
   ├─ `extractive` (default): Zero-LLM verbatim cited excerpts from approved KB guides
   ├─ `openai_compatible`: Self-hosted Ollama / vLLM / sovereign endpoint (JSON citations)
   ├─ `claude`: Optional Anthropic Claude backend
   └─ `disabled`: Red-flag emergency checks only
         │
         ▼
   [SafetyOutputGuard] ── blocks prescribing / dosing / definitive diagnosis ──▶ Safe clinician-referral fallback + review flag
```

## 2. Multilingual Red-Flag Detection & Review Governance

- **Catalog:** [`RedFlagCatalog.json`](backend/src/Modules/HealthMarket.Modules.Assistant/RedFlagCatalog.json) loaded and compiled once with linear-time `RegexOptions.NonBacktracking` in [`RedFlags.cs`](backend/src/Modules/HealthMarket.Modules.Assistant/RedFlags.cs).
- **Unicode normalization:** `NormalizeForMatch` decomposes diacritics (`FormD`) and maps West African hooked/dotted orthography (`ɓ/ɗ/ƙ/ƴ` and Yoruba/Igbo tone/subdot variants) to plain ASCII before matching so patients on standard keyboards still trigger emergency detection.
- **Categories (10):** `pregnancy`, `child_fever`, `anaphylaxis`, `self_harm`, `poisoning`, `cardiac`, `stroke`, `breathing`, `bleeding`, `unconscious`.
- **Languages (5):** English (`en`), Nigerian Pidgin (`pcm`), Hausa (`ha`), Yoruba (`yo`), Igbo (`ig`) — 50 rules total.

### Honest Review-Status Provenance

Not every rule in `RedFlagCatalog.json` has been signed off by a practicing clinician yet. Each rule explicitly declares its provenance in `reviewStatus`:

- `baseline_reviewed`: core rules reviewed during baseline clinical workflow testing.
- `community_draft_pending_clinical_review`: localized rules (`ha`, `yo`, `ig`, and expanded `pcm`/`en` templates) drafted for safety coverage and surfaced in the operations console under **Knowledge & Safety → Red-flag rules** awaiting native-speaker clinician validation during regional pilots.

Every addition or modification to `RedFlagCatalog.json` or `SafetyOutputGuard.cs` requires sign-off by a designated `clinical_reviewer` maintainer per [GOVERNANCE.md](GOVERNANCE.md).

## 3. Offline On-Device Fallback

In [`offline_red_flags.dart`](app/lib/features/assistant/offline_red_flags.dart), the Flutter patient app carries a deterministic, zero-network subset of the 5-language red-flag rules. When `/assistant/conversations` cannot be reached due to network failure (`DioExceptionType.connectionError`), urgent queries still trigger immediate emergency call chips locally instead of failing silently.

## 4. Safety Benchmark Results (CC-BY-4.0)

Reproducible anytime via `make benchmark` (`backend/tools/SafetyBenchmark` against [`benchmarks/red-flag-safety/`](benchmarks/red-flag-safety/README.md)):

- **Emergency cases:** 176 positives across 5 languages and 10 categories + 75 hard negatives (251 total).
- **Overall emergency recall:** **100.0%** (176/176)
- **Category match accuracy:** **100.0%** (176/176)
- **Hard-negative false positive rate:** **0.0%** (0/75)
- **p99 detector latency:** **609.6 µs** (`RegexOptions.NonBacktracking`)
- **Post-generation prescribing guardrail (`SafetyOutputGuard`):** **100.0%** (30/30 prompts blocked/passed as expected)

> **Benchmark scope caveat:** The 251-case benchmark measures curated regression patterns and hard negatives across the 5 supported languages. Real-world patient spelling variation, code-switching, and dialect coverage require ongoing clinical evaluation alongside native-speaking clinicians (`docs/FELLOWSHIP-ROADMAP.md`).

## 5. Human-in-the-Loop Clinical Oversight

- Users with the **`clinical_reviewer`** or **`admin`** role access the **Knowledge & Safety** workspace in the operations app (`GET/POST /admin/assistant/*`):
  - **Knowledge Lifecycle:** New medical guidance enters as `draft`, is invisible to retrieval until approved (`POST /documents/{id}/approve`), and can be retired immediately (`POST /documents/{id}/retire`).
  - **Safety Review Queue:** Automatically surfaces every emergency red-flag trigger, `SafetyOutputGuard` intervention (`guardrail_triggered = true`), escalation, and unhelpful patient feedback (`helpful = false` + optional comment) alongside the active `engine_provider`.
