-- A reviewer can send an application back for a specific fix (it waits in 'needs_changes' until the applicant resubmits)
-- or close it with a reason ('rejected', which pharmacies already had; labs and doctors get it now).
DO $$
DECLARE t record;
BEGIN
    FOR t IN SELECT * FROM (VALUES ('pharmacy', 'pharmacy'), ('lab', 'lab'), ('consult', 'doctor')) AS x(schema_name, table_name) LOOP
        EXECUTE format('ALTER TABLE %I.%I DROP CONSTRAINT IF EXISTS %I', t.schema_name, t.table_name, t.table_name || '_status_check');
        EXECUTE format($f$ALTER TABLE %I.%I ADD CONSTRAINT %I CHECK (status IN ('pending', 'needs_changes', 'active', 'suspended', 'rejected'))$f$,
                       t.schema_name, t.table_name, t.table_name || '_status_check');
    END LOOP;
END $$;

-- Every decision and resubmission, newest last. The latest row is what the applicant sees.
CREATE TABLE platform.application_review (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    owner_kind  text NOT NULL CHECK (owner_kind IN ('pharmacy', 'lab', 'doctor')),
    owner_id    uuid NOT NULL,
    decision    text NOT NULL CHECK (decision IN ('needs_changes', 'rejected', 'approved', 'resubmitted')),
    reason      text,
    doc_kinds   text[] NOT NULL DEFAULT '{}',
    reviewer_id uuid,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_application_review_owner ON platform.application_review (owner_kind, owner_id, created_at DESC);

-- A rider's bank account for payouts. The account number is encrypted; only its last four digits are readable.
-- The recipient code Paystack returns is what payouts use (delivery.rider.transfer_recipient).
CREATE TABLE delivery.rider_bank (
    rider_id      uuid PRIMARY KEY REFERENCES delivery.rider (user_id),
    bank_code     text   NOT NULL,
    bank_name     text   NOT NULL,
    account_enc   bytea  NOT NULL,
    account_last4 text   NOT NULL,
    account_name  text   NOT NULL,
    name_matches  boolean NOT NULL,
    verified_at   timestamptz NOT NULL DEFAULT now(),
    updated_at    timestamptz NOT NULL DEFAULT now()
);

-- Checking an account name asks the bank who owns a number, so it is limited per rider.
CREATE TABLE delivery.rider_bank_check (
    rider_id uuid NOT NULL,
    at       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_rider_bank_check ON delivery.rider_bank_check (rider_id, at DESC);
