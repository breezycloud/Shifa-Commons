# Governance Model — Shifa Commons

Shifa Commons is open-source Digital Public Infrastructure licensed under the **Apache License 2.0** (code) and **CC-BY-4.0** (multilingual safety datasets).

## 1. Guiding Principles

1. **Public utility first:** Core healthcare coordination workflows (consultations, prescriptions, medicine discovery, community delivery, clinical knowledge) work out-of-the-box at **zero platform commission** (`Deployment:Mode=commons`).
2. **Sovereign portability:** No mandatory cloud AI, proprietary video vendor, or single payment processor. Deploying clinics, NGOs, and health ministries keep complete custody of their database and models.
3. **Clinical accountability:** Emergency red-flag rules and clinical knowledge documents require named human clinical accountability before production reliance.

## 2. Roles & Maintainership

Currently in **founding steward transition**:

- **Core Maintainers:** Responsible for architecture integrity (`ArchitectureTests`), release security, dependency hygiene, and CI gates.
- **Clinical Safety Working Group (`clinical_reviewer` stewards):** Practicing pharmacists, physicians, and community health officers responsible for:
  - Reviewing and promoting `community_draft_pending_clinical_review` rules in `RedFlagCatalog.json` to `baseline_reviewed`.
  - Approving curriculum/guideline documents in `assistant.kb_document`.
  - Auditing `GuardrailTriggered` and unhelpful patient flags in production deployments.
- **Contributors:** Welcome across backend modules, Flutter accessibility, localization (`ha`, `yo`, `ig`, `pcm`, and new regional languages), documentation, and safety evaluation datasets. See [CONTRIBUTING.md](CONTRIBUTING.md).

## 3. Clinical Safety Change Policy

Any pull request modifying:
- `backend/src/Modules/HealthMarket.Modules.Assistant/RedFlagCatalog.json`
- `backend/src/Modules/HealthMarket.Modules.Assistant/RedFlags.cs` or `SafetyOutputGuard.cs`
- `app/lib/features/assistant/offline_red_flags.dart`
- `benchmarks/red-flag-safety/dataset.jsonl` or `non_prescribing_prompts.jsonl`

**must:**
1. Include test coverage in `benchmarks/red-flag-safety/` verifying `100%` recall on added emergency phrases and `0%` false-positive regressions on existing hard negatives (`make benchmark`).
2. Record clinical rationale and language-reviewer attribution in the PR description (see `.github/ISSUE_TEMPLATE/clinical_safety.md`).
3. Receive sign-off from at least one Core Maintainer and (as the working group scales) one Clinical Safety Working Group reviewer.

## 4. Transition to Multi-Organization Commons Stewardship

As part of the [Fellowship Roadmap](docs/FELLOWSHIP-ROADMAP.md), governance will expand from single-maintainer stewardship to an Advisory Steering Committee comprising participating primary health clinic operators, local open-source contributors, and clinical reviewers across target regions.
