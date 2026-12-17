-- Reminder sent before an unanswered failed delivery is cancelled. Null until that message has gone out.
ALTER TABLE orders.customer_order ADD COLUMN cancel_reminded_at timestamptz;

-- Where Paystack sends a rider's payout. Null until finance has saved a recipient code (RCP_…).
ALTER TABLE delivery.rider ADD COLUMN transfer_recipient text
    CHECK (transfer_recipient IS NULL OR transfer_recipient ~ '^RCP_[A-Za-z0-9]{1,40}$');

-- A payout is no longer proof that the money moved. Existing rows were recorded after a hand transfer, so they stay paid.
-- processing / pending still reduce the balance, so a retry cannot send the same money twice. failed does not.
ALTER TABLE delivery.rider_payout
    ADD COLUMN status text NOT NULL DEFAULT 'paid'
        CHECK (status IN ('processing', 'pending', 'paid', 'failed')),
    ADD COLUMN provider_reference text,
    ADD COLUMN failure text,
    ADD COLUMN recipient_code text
        CHECK (recipient_code IS NULL OR recipient_code ~ '^RCP_[A-Za-z0-9]{1,40}$');

CREATE UNIQUE INDEX ux_rider_payout_reference ON delivery.rider_payout (reference);
CREATE INDEX ix_rider_payout_open ON delivery.rider_payout (created_at)
    WHERE status IN ('processing', 'pending');
