.PHONY: dev dev-up dev-down dev-web test test-unit test-backend test-flutter benchmark secrets compose-check

SHELL := /usr/bin/env bash
TEST_PG ?= Host=127.0.0.1;Port=5432;Username=postgres;Password=postgres

## Boot local PostgreSQL 18 (PostGIS+pgvector) + Shifa Commons API
dev-up:
	docker compose up -d --build

## Boot full stack including Flutter web apps (requires Chromium-free build in Docker)
dev-web:
	docker compose --profile web up -d --build

## Boot PostgreSQL, API, and local Ollama container for open-weight AI
dev-ai:
	docker compose --profile ai up -d --build

dev-down:
	docker compose down

## Run dotnet API directly against containerized Postgres
dev:
	docker compose up -d db
	cd backend && ./run-dev.sh

## Generate a fresh .env with random cryptographic keys
secrets:
	chmod +x scripts/generate-secrets.sh
	./scripts/generate-secrets.sh

## Run fast unit & architecture tests (no database required)
test-unit:
	cd backend && env -u SSL_CERT_FILE dotnet test HealthMarket.slnx --no-restore --filter "FullyQualifiedName~UnitTests|FullyQualifiedName~ArchitectureTests"

## Run all backend tests against local containerized PostgreSQL 18
test-backend:
	docker compose up -d db
	@until docker compose exec -T db pg_isready -U postgres >/dev/null 2>&1; do sleep 1; done
	cd backend && env -u SSL_CERT_FILE HM_TEST_PG="$(TEST_PG)" dotnet test HealthMarket.slnx --no-restore

## Run multilingual clinical red-flag & output-guardrail benchmark and update SCORECARD.md
benchmark:
	cd backend && env -u SSL_CERT_FILE dotnet run --no-restore --project tools/SafetyBenchmark -- --out ../benchmarks/red-flag-safety

## Run Flutter analyzer and widget tests
test-flutter:
	cd app && flutter analyze && flutter test --no-pub

## Run full verification suite
test: test-backend benchmark test-flutter

## Validate compose files cleanly
compose-check:
	docker compose config --quiet
	docker compose --profile web --profile ai --profile storage --profile turn config --quiet
	JWT_SIGNING_KEY=x IDENTITY_OTP_PEPPER=x ENCRYPTION_FIELD_KEY=x FILESTORE_ENCRYPTION_KEY=x POSTGRES_PASSWORD=x MINIO_ROOT_PASSWORD=x docker compose -f deploy/compose.production.yml config --quiet
