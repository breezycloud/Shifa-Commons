-- Daily reconciliation of our payment records against the payment provider.
CREATE TABLE payments.reconciliation_run (
    day          date PRIMARY KEY,
    gateway      text NOT NULL,
    checked      int  NOT NULL,
    issues       int  NOT NULL,
    auto_fixed   int  NOT NULL,
    finished_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE payments.reconciliation_issue (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    day             date NOT NULL,
    reference       text NOT NULL,
    kind            text NOT NULL CHECK (kind IN ('missing_locally', 'missing_at_gateway', 'amount_mismatch')),
    our_amount      bigint,
    gateway_amount  bigint,
    created_at      timestamptz NOT NULL DEFAULT now(),
    resolved_at     timestamptz,
    resolved_by     uuid,
    note            text,
    UNIQUE (reference, kind)
);
CREATE INDEX ix_recon_open ON payments.reconciliation_issue (day) WHERE resolved_at IS NULL;

-- Vendor statements read the ledger by account and time.
CREATE INDEX IF NOT EXISTS ix_ledger_account_time ON payments.ledger_entry (account, created_at DESC);
