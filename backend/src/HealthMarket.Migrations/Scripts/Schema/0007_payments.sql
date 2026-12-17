CREATE SCHEMA IF NOT EXISTS payments;

CREATE TABLE payments.payment (
    id                 uuid PRIMARY KEY,
    order_id           uuid   NOT NULL,
    customer_id        uuid   NOT NULL,
    pharmacy_id        uuid   NOT NULL,
    gateway            text   NOT NULL,
    reference          text   NOT NULL UNIQUE,
    status             text   NOT NULL CHECK (status IN ('initialized', 'succeeded', 'failed', 'refunded', 'partially_refunded')),
    amount_kobo        bigint NOT NULL CHECK (amount_kobo > 0),
    commission_kobo    bigint NOT NULL CHECK (commission_kobo >= 0),
    authorization_url  text,
    created_at         timestamptz NOT NULL DEFAULT now(),
    paid_at            timestamptz
);
CREATE INDEX ix_payment_order ON payments.payment (order_id);
CREATE UNIQUE INDEX uq_payment_order_succeeded ON payments.payment (order_id) WHERE status = 'succeeded';

-- Raw webhooks are stored before processing; (gateway, event_key) dedupes retries.
CREATE TABLE payments.webhook_inbox (
    id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    gateway       text NOT NULL,
    event_key     text NOT NULL,
    payload       jsonb NOT NULL,
    received_at   timestamptz NOT NULL DEFAULT now(),
    processed_at  timestamptz,
    error         text,
    UNIQUE (gateway, event_key)
);

-- Commission: the most specific active rule wins (vendor > vendor kind).
CREATE TABLE payments.commission_rule (
    id              int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    vendor_kind     text NOT NULL CHECK (vendor_kind IN ('pharmacy', 'lab', 'doctor', 'delivery')),
    vendor_id       uuid,
    rate_bps        int    NOT NULL CHECK (rate_bps BETWEEN 0 AND 10000),   -- 1000 = 10%
    flat_kobo       bigint NOT NULL DEFAULT 0,
    effective_from  timestamptz NOT NULL DEFAULT now(),
    effective_to    timestamptz
);
CREATE INDEX ix_commission_lookup ON payments.commission_rule (vendor_kind, vendor_id, effective_from DESC);

-- Double-entry, append-only. Every transaction's debits equal its credits.
CREATE TABLE payments.ledger_entry (
    id           bigint GENERATED ALWAYS AS IDENTITY,
    txn_id       uuid    NOT NULL,
    account      text    NOT NULL,          -- customer:{id}, platform:commission, vendor:{id}:payable, gateway:clearing
    direction    char(1) NOT NULL CHECK (direction IN ('D', 'C')),
    amount_kobo  bigint  NOT NULL CHECK (amount_kobo > 0),
    currency     char(3) NOT NULL DEFAULT 'NGN',
    memo         text,
    created_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (id, created_at)
) PARTITION BY RANGE (created_at);
CREATE TABLE payments.ledger_entry_default PARTITION OF payments.ledger_entry DEFAULT;
CREATE INDEX ix_ledger_account_time ON payments.ledger_entry (account, created_at DESC);
CREATE INDEX ix_ledger_txn          ON payments.ledger_entry (txn_id);

-- Reusable card authorisations / bank mandates for recurring refills. Code stays encrypted.
CREATE TABLE payments.payment_authorization (
    id                 uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id            uuid NOT NULL,
    gateway            text NOT NULL,
    kind               text NOT NULL CHECK (kind IN ('card', 'mandate')),
    authorization_enc  bytea NOT NULL,
    label              text NOT NULL,        -- "Visa •• 4421"
    reusable           boolean NOT NULL DEFAULT true,
    revoked_at         timestamptz,
    created_at         timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_payment_auth_user ON payments.payment_authorization (user_id) WHERE revoked_at IS NULL;

-- One refund per payment at launch (full refunds on cancellation/rejection). Partial refunds: add a line table.
CREATE TABLE payments.refund (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    payment_id    uuid NOT NULL UNIQUE REFERENCES payments.payment (id),
    order_id      uuid NOT NULL,
    amount_kobo   bigint NOT NULL CHECK (amount_kobo > 0),
    status        text NOT NULL DEFAULT 'requested' CHECK (status IN ('requested', 'processing', 'succeeded', 'failed')),
    reason        text NOT NULL,
    last_error    text,
    created_at    timestamptz NOT NULL DEFAULT now(),
    completed_at  timestamptz
);
CREATE INDEX ix_refund_open ON payments.refund (created_at) WHERE status IN ('requested', 'processing', 'failed');
