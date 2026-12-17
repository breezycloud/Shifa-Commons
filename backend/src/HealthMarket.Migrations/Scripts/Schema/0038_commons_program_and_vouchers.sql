-- Zero-commission NGO / program settlement mode (allows 0-kobo free care) and sponsor vouchers.
DO $do$
DECLARE
    c_name text;
BEGIN
    SELECT conname INTO c_name
    FROM pg_constraint
    WHERE conrelid = 'payments.payment'::regclass
      AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%amount_kobo%';
    IF c_name IS NOT NULL THEN
        EXECUTE format('ALTER TABLE payments.payment DROP CONSTRAINT %I', c_name);
    END IF;
END
$do$;

ALTER TABLE payments.payment
    ADD CONSTRAINT payment_amount_kobo_check CHECK (amount_kobo > 0 OR gateway = 'program'),
    ADD COLUMN IF NOT EXISTS voucher_code text,
    ADD COLUMN IF NOT EXISTS subsidy_kobo bigint NOT NULL DEFAULT 0 CHECK (subsidy_kobo >= 0);

CREATE TABLE IF NOT EXISTS payments.program_voucher (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    code          text NOT NULL UNIQUE,
    program_name  text NOT NULL,
    discount_kind text NOT NULL CHECK (discount_kind IN ('full', 'fixed', 'percent')),
    value         bigint NOT NULL CHECK (value >= 0),
    max_uses      int CHECK (max_uses IS NULL OR max_uses > 0),
    used_count    int NOT NULL DEFAULT 0 CHECK (used_count >= 0),
    expires_at    timestamptz,
    is_active     boolean NOT NULL DEFAULT true,
    created_by    uuid,
    created_at    timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS payments.voucher_redemption (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    voucher_id    uuid NOT NULL REFERENCES payments.program_voucher (id),
    payable_kind  text NOT NULL,
    payable_id    uuid NOT NULL,
    user_id       uuid NOT NULL,
    subsidy_kobo  bigint NOT NULL CHECK (subsidy_kobo >= 0),
    redeemed_at   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (voucher_id, payable_kind, payable_id)
);

CREATE INDEX IF NOT EXISTS ix_voucher_redemption_payable ON payments.voucher_redemption (payable_kind, payable_id);
