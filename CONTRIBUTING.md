# Contributing to Shifa Commons

Thank you for helping build sovereign, zero-commission Healthcare Digital Public Infrastructure.

## Ways to Contribute

- **Multilingual Clinical Safety Rules & Benchmarks:** Help clinically review `community_draft_pending_clinical_review` rules in `RedFlagCatalog.json` or expand benchmarks (`en`, `pcm`, `ha`, `yo`, `ig`, or new languages).
- **Modular Monolith Backend (.NET 10):** Bug fixes, new settlement/FHIR/DHIS2 integrations inside bounded contexts, or pgvector optimization.
- **Offline-Resilient Flutter UI & Accessibility:** Low-bandwidth improvements, screen-reader semantics, and localization across the 6 role apps.
- **Self-Hosting & Documentation:** clinic deployment guides, systemd/Traefik/Caddy reverse-proxy recipes, SMS gateway adapters (RapidPro/Kannel).

## Development Workflow

1. Copy/generate environment secrets locally (never commit `.env` or real keys):
   ```bash
   ./scripts/generate-secrets.sh
   ```
2. Run unit, architecture, integration tests (using local PostgreSQL container) and benchmarks before opening a PR:
   ```bash
   make test-backend
   make benchmark
   make test-flutter
   make compose-check
   ```
3. **Respect Module Boundaries:** `ArchitectureTests` enforce that modules communicate strictly through `HealthMarket.Contracts`, never cross-referencing module assemblies, payment gateways outside `Payments`, or AI providers outside `Assistant`.
4. **Clinical Safety Reviews:** Changes touching `RedFlagCatalog.json`, `RedFlags.cs`, `SafetyOutputGuard.cs`, or `offline_red_flags.dart` must pass `make benchmark` (`100%` emergency recall, `0%` hard-negative regression) and use the **Clinical Safety** checklist in your PR.

See [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community expectations.
