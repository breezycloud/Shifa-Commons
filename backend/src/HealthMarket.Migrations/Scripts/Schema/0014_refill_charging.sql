-- Refill T-0 charging: saved payment methods, per-occurrence refill runs, order expiry per order.

-- Orders created by the refill engine get a longer payment window (bank mandates can settle slowly).
ALTER TABLE orders.customer_order
    ADD COLUMN source     text NOT NULL DEFAULT 'app' CHECK (source IN ('app', 'refill')),
    ADD COLUMN expires_at timestamptz;
UPDATE orders.customer_order SET expires_at = created_at + interval '30 minutes' WHERE status = 'pending_payment';
DROP INDEX orders.ix_order_pending_payment;
CREATE INDEX ix_order_pending_payment ON orders.customer_order (expires_at) WHERE status = 'pending_payment';

-- Customer opted in to saving the card at checkout (NDPA: explicit consent per payment).
ALTER TABLE payments.payment
    ADD COLUMN save_authorization       boolean NOT NULL DEFAULT false,
    ADD COLUMN payment_authorization_id uuid;

-- Keyed fingerprint of the authorization code, so the same card is saved once per customer.
ALTER TABLE payments.payment_authorization ADD COLUMN fingerprint bytea;
CREATE UNIQUE INDEX uq_payment_auth_fingerprint
    ON payments.payment_authorization (user_id, gateway, fingerprint) WHERE revoked_at IS NULL;

ALTER TABLE refills.plan
    ADD COLUMN hold_reason         text CHECK (hold_reason IN (
                                       'prescription_invalid', 'price_increase', 'payment_failed',
                                       'payment_method_unavailable', 'out_of_stock', 'pharmacy_unavailable')),
    ADD COLUMN last_subtotal_kobo  bigint,
    -- Charge automatically only if the subtotal rose by at most this much since the last refill.
    ADD COLUMN max_increase_bps    int NOT NULL DEFAULT 1000 CHECK (max_increase_bps BETWEEN 0 AND 10000);

-- One row per scheduled occurrence. (plan_id, run_on) is the idempotency key that stops a
-- refill from ever being charged twice, across retries, crashes and API replicas.
CREATE TABLE refills.run (
    plan_id     uuid NOT NULL REFERENCES refills.plan (id) ON DELETE CASCADE,
    run_on      date NOT NULL,
    status      text NOT NULL CHECK (status IN ('processing', 'awaiting_payment', 'succeeded', 'failed', 'held')),
    attempts    smallint NOT NULL DEFAULT 0,
    -- New for every genuine attempt, kept when a crashed pass is resumed. Used as the order id,
    -- so resuming finds the same order and a fresh attempt never collides with a cancelled one.
    attempt_id  uuid NOT NULL DEFAULT uuidv7(),
    order_id    uuid,
    last_error  text,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (plan_id, run_on)
);
CREATE UNIQUE INDEX uq_run_order ON refills.run (order_id) WHERE order_id IS NOT NULL;
CREATE INDEX ix_plan_due_unheld ON refills.plan (next_run_on) WHERE status = 'active' AND hold_reason IS NULL;
