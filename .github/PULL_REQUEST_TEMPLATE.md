## Summary
Describe the changes cleanly.

## Verification Checklist
- [ ] Backend unit, architecture, and integration tests pass (`make test-backend`)
- [ ] Multilingual clinical safety benchmark passes (`make benchmark`) — required for any `Assistant` / `RedFlagCatalog` change
- [ ] Flutter analyze and widget tests pass (`make test-flutter`)
- [ ] Docker Compose validation passes (`make compose-check`)
- [ ] No secrets, private credentials, or unencrypted clinical caching introduced
- [ ] Clinical safety PRs include clinician/language reviewer sign-off (`GOVERNANCE.md`)
