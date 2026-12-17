-- Payments for any payable (pharmacy order, doctor consultation, lab booking) and bank mandates.

ALTER TABLE payments.payment
    ADD COLUMN payable_kind text NOT NULL DEFAULT 'order' CHECK (payable_kind IN ('order', 'consult', 'lab')),
    ADD COLUMN payable_id   uuid,
    ADD COLUMN vendor_kind  text NOT NULL DEFAULT 'pharmacy' CHECK (vendor_kind IN ('pharmacy', 'doctor', 'lab')),
    ADD COLUMN vendor_id    uuid;
UPDATE payments.payment SET payable_id = order_id, vendor_id = pharmacy_id;
ALTER TABLE payments.payment
    ALTER COLUMN payable_id SET NOT NULL,
    ALTER COLUMN vendor_id  SET NOT NULL,
    ALTER COLUMN order_id   DROP NOT NULL,
    ALTER COLUMN pharmacy_id DROP NOT NULL,
    ALTER COLUMN payable_kind DROP DEFAULT,
    ALTER COLUMN vendor_kind  DROP DEFAULT;
DROP INDEX payments.uq_payment_order_succeeded;
DROP INDEX payments.ix_payment_order;
CREATE UNIQUE INDEX uq_payment_payable_succeeded ON payments.payment (payable_kind, payable_id) WHERE status = 'succeeded';
CREATE INDEX ix_payment_payable ON payments.payment (payable_kind, payable_id);
CREATE INDEX ix_payment_vendor_paid ON payments.payment (vendor_kind, vendor_id, paid_at DESC) WHERE status = 'succeeded';
CREATE INDEX ix_payment_paid_at ON payments.payment (paid_at) WHERE status = 'succeeded';

ALTER TABLE payments.refund
    ADD COLUMN payable_kind text NOT NULL DEFAULT 'order',
    ADD COLUMN payable_id   uuid;
UPDATE payments.refund SET payable_id = order_id;
ALTER TABLE payments.refund
    ALTER COLUMN payable_id SET NOT NULL,
    ALTER COLUMN order_id DROP NOT NULL,
    ALTER COLUMN payable_kind DROP DEFAULT,
    -- full refunds are the norm; partial refunds (e.g. late consult cancellation fee) are allowed
    ADD COLUMN refund_reference text;

-- Bank direct-debit mandate requests: pending until the bank confirms (webhook or verification poll).
CREATE TABLE payments.mandate_request (
    reference     text PRIMARY KEY,
    user_id       uuid NOT NULL,
    gateway       text NOT NULL,
    status        text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'active', 'failed', 'expired')),
    redirect_url  text NOT NULL,
    payment_authorization_id uuid,
    created_at    timestamptz NOT NULL DEFAULT now(),
    resolved_at   timestamptz
);
CREATE INDEX ix_mandate_pending ON payments.mandate_request (created_at) WHERE status = 'pending';
CREATE INDEX ix_mandate_user ON payments.mandate_request (user_id, created_at DESC);

-- Payout subaccounts for doctors and labs (pharmacies already have one).
ALTER TABLE consult.doctor ADD COLUMN gateway_subaccount text;
ALTER TABLE lab.lab        ADD COLUMN gateway_subaccount text;

-- Unpaid holds expire so a slot is not blocked forever by an abandoned checkout.
ALTER TABLE consult.booking
    ADD COLUMN expires_at      timestamptz,
    ADD COLUMN cancelled_by    uuid,
    ADD COLUMN cancel_reason   text,
    ADD COLUMN refund_kobo     bigint,
    ADD COLUMN notes           text,             -- doctor's clinical notes, shown to the patient
    ADD COLUMN started_at      timestamptz,
    ADD COLUMN completed_at    timestamptz,
    ADD COLUMN video_room_name text,
    ADD COLUMN video_room_url  text;
UPDATE consult.booking SET expires_at = created_at + interval '15 minutes' WHERE status = 'pending_payment';
CREATE INDEX ix_booking_pending_payment ON consult.booking (expires_at) WHERE status = 'pending_payment';
CREATE INDEX ix_booking_doctor_day ON consult.booking (doctor_id, starts_at) WHERE status IN ('confirmed', 'in_progress');

ALTER TABLE lab.booking
    ADD COLUMN expires_at    timestamptz,
    ADD COLUMN cancelled_by  uuid,
    ADD COLUMN cancel_reason text,
    ADD COLUMN phlebotomist_user_id uuid,
    ADD COLUMN collected_at  timestamptz,
    ADD COLUMN updated_at    timestamptz NOT NULL DEFAULT now();
UPDATE lab.booking SET expires_at = created_at + interval '30 minutes' WHERE status = 'pending_payment';
CREATE INDEX ix_lab_booking_pending_payment ON lab.booking (expires_at) WHERE status = 'pending_payment';
ALTER TABLE lab.booking DROP CONSTRAINT booking_status_check;
ALTER TABLE lab.booking ADD CONSTRAINT booking_status_check CHECK (status IN (
    'pending_payment', 'confirmed', 'sample_collected', 'processing', 'results_ready', 'cancelled', 'expired'));
ALTER TABLE consult.booking DROP CONSTRAINT booking_status_check;
ALTER TABLE consult.booking ADD CONSTRAINT booking_status_check CHECK (status IN (
    'pending_payment', 'confirmed', 'in_progress', 'completed', 'cancelled', 'no_show', 'expired'));
-- Expired holds must not block the slot either.
ALTER TABLE consult.booking DROP CONSTRAINT ex_booking_no_overlap;
ALTER TABLE consult.booking ADD CONSTRAINT ex_booking_no_overlap EXCLUDE USING gist (
    doctor_id WITH =, tstzrange(starts_at, ends_at) WITH &&) WHERE (status NOT IN ('cancelled', 'no_show', 'expired'));

-- Commission lookup is now by vendor kind as well.
CREATE INDEX IF NOT EXISTS ix_commission_kind ON payments.commission_rule (vendor_kind, effective_from DESC);
