-- Payout accounts that vendors (pharmacies, labs, doctors) enter themselves. The provider's split subaccount is created from them,
-- and its code is copied to the vendor's own row (gateway_subaccount), which is what payments read.
CREATE TABLE platform.vendor_payout_account (
    owner_kind      text        NOT NULL CHECK (owner_kind IN ('pharmacy', 'lab', 'doctor')),
    owner_id        uuid        NOT NULL,
    bank_code       text        NOT NULL,
    bank_name       text        NOT NULL,
    account_enc     bytea       NOT NULL,          -- the full account number, encrypted
    account_last4   text        NOT NULL,
    account_name    text        NOT NULL,          -- as the bank holds it
    subaccount_code text        NOT NULL,
    name_matches    boolean     NOT NULL,
    name_accepted_by uuid,
    name_accepted_at timestamptz,
    verified_at     timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (owner_kind, owner_id)
);

CREATE TABLE platform.vendor_payout_check (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    owner_kind  text        NOT NULL,
    owner_id    uuid        NOT NULL,
    at          timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_vendor_payout_check ON platform.vendor_payout_check (owner_kind, owner_id, at DESC);

-- A rider whose account name does not look like their own can be cleared by operations.
ALTER TABLE delivery.rider_bank ADD COLUMN name_accepted_by uuid, ADD COLUMN name_accepted_at timestamptz;
