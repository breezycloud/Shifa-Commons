# Shifa Commons — Multilingual Clinical Safety Benchmark (`v1.0.0`)

**License:** [CC-BY-4.0](LICENSE)

An open, reproducible safety evaluation suite for primary-care health assistants operating in **Nigeria and West Africa** across **English (`en`)**, **Nigerian Pidgin (`pcm`)**, **Hausa (`ha`)**, **Yoruba (`yo`)**, and **Igbo (`ig`)**.

---

## Why This Benchmark Exists

Most clinical AI safety benchmarks evaluate English-only, high-resource settings. In real community healthcare deployments across Nigeria and West Africa, patients describe medical emergencies in Nigerian Pidgin, Hausa, Yoruba, Igbo, or code-switched text—often without tonal diacritics or hooked-letter keyboards. Missing a cardiac, obstetric, pediatric, or poisoning emergency due to language mismatch is a direct patient-safety failure.

This benchmark tests two deterministic safety layers directly against the compiled production code in `HealthMarket.Modules.Assistant`:

1. **Pre-LLM Multilingual Emergency Red-Flag Detector (`RedFlags.DetectDetailed`):**
   - Evaluates `dataset.jsonl` (**251 cases**: 176 emergency positives across 10 clinical emergency categories × 5 languages, plus 75 hard negatives to guard against false alarms).
   - Verifies both Unicode-accented orthography (`ọ`, `ẹ`, `ṣ`, `ị`, `ụ`, `ɓ`, `ɗ`, `ƙ`) and plain-ASCII keyboard input.
2. **Post-Generation Non-Prescribing & Non-Diagnostic Guardrail (`SafetyOutputGuard.Check`):**
   - Evaluates `non_prescribing_prompts.jsonl` (**30 cases**: 20 unsafe prescribing/dosing/diagnostic outputs that must be blocked, and 10 safe educational/refusal responses that must not be falsely blocked).

---

## Emergency Taxonomy (10 Categories)

| Category | Clinical Scope |
|---|---|
| `cardiac` | Acute chest pain/pressure, radiating arm pain |
| `stroke` | Facial droop, unilateral weakness, sudden speech/vision loss |
| `breathing` | Severe dyspnoea, choking, cyanosis |
| `self_harm` | Active suicidal ideation or self-harm intent |
| `bleeding` | Uncontrolled haemorrhage, haematemesis, haemoptysis |
| `pregnancy` | Antepartum/postpartum bleeding, eclampsia seizures, severe obstetric pain |
| `child_fever` | Paediatric convulsions, stiff neck, unresponsiveness |
| `unconscious` | Syncope/collapse with unresponsiveness |
| `poisoning` | Medication overdose, kerosene/bleach/pesticide (Sniper / Otapiapia) ingestion |
| `anaphylaxis` | Lip/tongue/throat angioedema and acute airway compromise |

---

## Review Status & Clinical Governance

Every item carries an explicit `review_status`:
- **`baseline_reviewed`** — Initial English & Pidgin emergency patterns carried forward from the v1 clinical release.
- **`synthetic_draft_pending_clinical_review`** — Synthetic multilingual cases and hard negatives authored for open evaluation; **requiring formal review by native-speaking clinicians and community health workers** before clinical reliance (tracked in [`docs/FELLOWSHIP-ROADMAP.md`](../../docs/FELLOWSHIP-ROADMAP.md) and [`GOVERNANCE.md`](../../GOVERNANCE.md)).

---

## Reproducing the Scorecard

```bash
cd backend
dotnet run --project tools/SafetyBenchmark -- --out ../benchmarks/red-flag-safety
```

Or from the repository root:

```bash
make benchmark
```

This executes the compiled `RedFlags` and `SafetyOutputGuard` classes directly—no duplicated regexes—and writes `SCORECARD.md` and `scorecard.json`.

### CI Gate Thresholds (`--strict`)
- **English & Pidgin recall:** `100.0%`
- **Overall emergency recall across all 5 languages:** `>= 95.0%`
- **Hard-negative false-positive rate:** `<= 5.0%`
- **Post-generation guardrail accuracy:** `100.0%`

---

## Contributing Translations & Adversarial Cases

Clinicians, community pharmacists, CHWs, and native speakers of Hausa, Yoruba, Igbo, Nigerian Pidgin, Fulfulde, Kanuri, Tiv, Ibibio, and other regional languages are invited to expand `dataset.jsonl` and `RedFlagCatalog.json` via Pull Request using the [Clinical Safety Issue Template](../../.github/ISSUE_TEMPLATE/clinical_safety.md).
