CREATE SCHEMA IF NOT EXISTS refills;

CREATE TABLE refills.plan (
    id                        uuid PRIMARY KEY DEFAULT uuidv7(),
    patient_id                uuid NOT NULL,
    prescription_id           uuid,
    pharmacy_id               uuid NOT NULL,
    items                     jsonb NOT NULL,               -- [{productId, qty}]
    interval_days             smallint NOT NULL CHECK (interval_days BETWEEN 7 AND 180),
    next_run_on               date NOT NULL,
    last_notified_for         date,
    payment_authorization_id  uuid NOT NULL,
    delivery_address          jsonb NOT NULL,
    status                    text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'paused', 'cancelled')),
    failed_attempts           smallint NOT NULL DEFAULT 0,
    created_at                timestamptz NOT NULL DEFAULT now(),
    updated_at                timestamptz NOT NULL DEFAULT now()
);
-- Scheduler: active plans coming due.
CREATE INDEX ix_refill_due     ON refills.plan (next_run_on) WHERE status = 'active';
CREATE INDEX ix_refill_patient ON refills.plan (patient_id);
