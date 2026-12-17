-- Payout recipients for providers that pay out by account number rather than by a saved recipient (Flutterwave).
-- The code (RCP_flw...) is what rider rows keep; the account number lives here, encrypted, inside the payments module.
CREATE TABLE payments.payout_recipient (
    code          text PRIMARY KEY CHECK (code ~ '^RCP_[A-Za-z0-9]{1,40}$'),
    gateway       text        NOT NULL,
    bank_code     text        NOT NULL,
    account_enc   bytea       NOT NULL,
    account_last4 text        NOT NULL,
    account_name  text        NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now()
);
