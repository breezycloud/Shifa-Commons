# Fellowship Roadmap (12-Month Milestone Plan)

Shifa Commons enters fellowship readiness with a verified modular monolith backend, multi-app Flutter client, zero-commission Commons billing & voucher engine, and deterministic multilingual safety pipeline. The roadmap below focuses on clinical validation, low-connectivity resilience, and public-health interoperability with partner clinics and NGOs.

## Quarter 1: Native Clinician Co-Design & Safety Catalog Validation
- Convene practicing clinicians and community pharmacists fluent in **Hausa, Yoruba, Igbo, Nigerian Pidgin, and English** to clinically audit all `community_draft_pending_clinical_review` rules in [`RedFlagCatalog.json`](backend/src/Modules/HealthMarket.Modules.Assistant/RedFlagCatalog.json).
- Expand `benchmarks/red-flag-safety/` with real anonymized patient phrasings, phonetic misspellings, and code-switched queries across maternal, neonatal, infectious, and chronic disease presentations.
- Curate an openly licensed Starter Clinical KB Pack (FMOH Primary Health Care Standing Orders, WHO ORS/malaria/maternal danger-sign pamphlets) ready for one-click import and review in `Knowledge & Safety`.

## Quarter 2: Low-Bandwidth & SMS/USSD Community Clinic Bridge
- Build a bidirectional open-source **RapidPro / Africa's Talking webhook bridge** sample service (`tools/sms-relay`) for OTPs, prescription reminders, and emergency red-flag guidance on feature phones without smartphone ownership.
- Measure real-world bandwidth and battery usage of WebRTC audio-fallback (`<= 220 kbps` low-data mode) and chunked prescription uploads across 2G/3G networks in peri-urban and rural primary health centers.
- Introduce signed, read-only offline clinical first-aid & maternal reference bundles synced cleanly for community health extension workers (CHEWs).

## Quarter 3: Pilot Deployments & Operational Hardening
- Partner with 1–2 NGO primary healthcare networks for a supervised zero-commission **Commons mode** pilot (free/voucher-subsidized antenatal & essential medicine fulfillment).
- Measure false-positive/false-negative red-flag escalations, `SafetyOutputGuard` trigger rates, KB excerpt citation quality, and pharmacist/clinician workflow latency in the field.
- Expand language support beyond West African languages (e.g., Swahili, Amharic, French, Arabic) through community-contributed rule packs and evaluation sets.

## Quarter 4: Health Interoperability & External Audits
- Add opt-in adapters inside bounded contexts for **HL7 FHIR R4** (Patient, MedicationRequest, DiagnosticReport) and **DHIS2** aggregate reporting while preserving modular monolith isolation.
- Publish an independent clinical-safety & security penetration audit report (building on [`SECURITY-ASSESSMENT.md`](uat/SECURITY-ASSESSMENT.md)) alongside multi-organization governance charter onboarding (`GOVERNANCE.md`).
