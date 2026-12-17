-- What riders earn, and what they have been paid. Amounts are what the rider receives, in kobo.
-- An earning is written in the same transaction as the delivery (or failed trip) it pays for.
-- A payout is recorded by finance after the money has been sent; the balance is earnings less payouts.
CREATE TABLE delivery.rider_earning (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    rider_id    uuid   NOT NULL REFERENCES delivery.rider (user_id),
    job_id      uuid   NOT NULL REFERENCES delivery.job (id),
    kind        text   NOT NULL CHECK (kind IN ('delivery', 'failed_trip')),
    amount_kobo bigint NOT NULL CHECK (amount_kobo > 0),
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_rider_earning_rider ON delivery.rider_earning (rider_id, created_at DESC);
CREATE INDEX ix_rider_earning_job   ON delivery.rider_earning (job_id);

CREATE TABLE delivery.rider_payout (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    rider_id    uuid   NOT NULL REFERENCES delivery.rider (user_id),
    amount_kobo bigint NOT NULL CHECK (amount_kobo > 0),
    reference   text   NOT NULL CHECK (length(reference) BETWEEN 3 AND 80),
    note        text   CHECK (length(note) <= 300),
    paid_by     uuid   NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_rider_payout_rider ON delivery.rider_payout (rider_id, created_at DESC);
