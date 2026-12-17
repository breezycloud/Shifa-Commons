-- Platform-wide infrastructure: extensions, outbox, idempotency, audit, partition helper.
CREATE EXTENSION IF NOT EXISTS citext;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS postgis;
CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE SCHEMA IF NOT EXISTS platform;

CREATE TABLE platform.outbox (
    id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    type          text        NOT NULL,
    payload       jsonb       NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    available_at  timestamptz NOT NULL DEFAULT now(),
    attempts      int         NOT NULL DEFAULT 0,
    last_error    text,
    processed_at  timestamptz
);
-- Dispatcher scans only unprocessed rows, oldest first.
CREATE INDEX ix_outbox_pending ON platform.outbox (available_at, id) WHERE processed_at IS NULL;

CREATE TABLE platform.idempotency_key (
    user_id       uuid        NOT NULL,
    key           text        NOT NULL,
    request_hash  bytea       NOT NULL,
    response      jsonb,
    created_at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, key)
);
CREATE INDEX ix_idempotency_created ON platform.idempotency_key (created_at);

-- Creates this month's and the next N monthly partitions of a RANGE(timestamptz)-partitioned table.
CREATE OR REPLACE FUNCTION platform.ensure_monthly_partitions(parent text, months_ahead int DEFAULT 3)
RETURNS void LANGUAGE plpgsql AS $fn$
DECLARE
    m    date;
    part text;
BEGIN
    FOR i IN 0..months_ahead LOOP
        m    := (date_trunc('month', now()) + make_interval(months => i))::date;
        part := parent || '_' || to_char(m, 'YYYYMM');
        EXECUTE format('CREATE TABLE IF NOT EXISTS %s PARTITION OF %s FOR VALUES FROM (%L) TO (%L)',
                       part, parent, m, (m + interval '1 month')::date);
    END LOOP;
END
$fn$;

CREATE TABLE platform.audit_log (
    id         bigint GENERATED ALWAYS AS IDENTITY,
    actor_id   uuid,
    action     text        NOT NULL,
    entity     text        NOT NULL,
    entity_id  text        NOT NULL,
    before     jsonb,
    after      jsonb,
    at         timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (id, at)
) PARTITION BY RANGE (at);
CREATE TABLE platform.audit_log_default PARTITION OF platform.audit_log DEFAULT;
CREATE INDEX ix_audit_entity ON platform.audit_log (entity, entity_id, at DESC);
CREATE INDEX ix_audit_actor  ON platform.audit_log (actor_id, at DESC);
