# Privacy & Data Protection — Shifa Commons

Shifa Commons treats health records as sensitive public-interest stewardship, never monetization inventory.

## 1. Encryption & Key Separation

- **Field-level encryption (`Encryption:FieldKey`):** 32-byte AES-256-GCM encryption applied in-process (`IFieldEncryption`) to sensitive clinical and payout fields including patient health profiles (allergies, conditions, current medications, genotype), diagnostic lab results, bank account numbers, saved payment authorizations, and third-party integration credentials stored in PostgreSQL.
- **File store encryption (`FileStore:EncryptionKey`):** Uploaded prescriptions, lab PDFs/images, and facility verification documents are validated by magic-byte content sniffing (`FileSniffer` — client MIME headers are never trusted) and encrypted at rest before hitting local disk or S3-compatible object storage (such as self-hosted MinIO).
- **OTP & Identity tokens:** One-time passcodes are HMAC-peppered (`Identity:OtpPepper`); JWT access tokens expire in 15 minutes with refresh token rotation and theft detection.

## 2. Explicit Purpose-Bound Consent

- **Assistant Health Profile Consent (`assistant`):** The health assistant **never reads** a patient's allergies, medications, conditions, or genotype unless the patient explicitly opts in during onboarding or in **Profile → Privacy and data**. Turning it off takes effect immediately.
- **SMS / Notification Controls:** Patients can choose per-channel SMS preferences (`all`, `important`, `off`) and opt in/out of non-transactional updates independently. Security OTPs are always delivered.

## 3. Data Subject Rights (NDPA 2023 Alignment)

Self-service endpoints aligned with the Nigeria Data Protection Act (NDPA) 2023 and general global health-data rights:

- **Full JSON Data Export (`GET /api/v1/me/data-export`):** Each bounded module (`IPersonalData`) contributes its slice — profile, addresses, dependants, health profile, consents, orders, prescriptions, consultations, lab bookings, and assistant history — downloadable directly from the patient app (`shifa-my-data.json`).
- **Right to Erasure (`POST /api/v1/me/delete-account`):** Blocks erasure cleanly while open orders/consultations are active so patients or funds are never stranded, then anonymizes/erases identity, addresses, and clinical profiles across modules cleanly. `Privacy:DeleteClinicalFilesOnErasure` allows deploying organizations to match local pharmacy/laboratory statutory record-retention law (`false` by default).

## 4. Client Caching Boundaries (Flutter App)

- [`PublicCache`](app/lib/core/cache/public_cache.dart) uses a strict compile-time key allowlist (`{'public_config', 'popular_products'}`). Attempting to read or write clinical keys throws `ArgumentError`.
- Prescriptions, health profiles, consultation transcripts, and lab results are **never persisted unencrypted** to local disk cache.

## 5. Self-Hosted AI Data Residency

When deployed with `Assistant:Provider=extractive` (default) or `openai_compatible` pointed at a facility's local Ollama/vLLM container (`--profile ai`), **zero patient queries or health context leave the deploying organization's infrastructure.** External cloud APIs (`claude`, `paystack`, `flutterwave`, `daily`, `fcm`) are strictly opt-in.
