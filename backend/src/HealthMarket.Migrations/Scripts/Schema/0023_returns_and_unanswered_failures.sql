-- After a failed delivery the package travels back; the pharmacy confirms it. A retry waits for that,
-- a cancellation restocks only then, and failures the customer never answers are cancelled automatically.
ALTER TABLE orders.customer_order
    ADD COLUMN awaiting_return    boolean NOT NULL DEFAULT false,
    ADD COLUMN retry_requested    boolean NOT NULL DEFAULT false,
    ADD COLUMN delivery_failed_at timestamptz,
    ADD COLUMN returned_at        timestamptz;

DROP INDEX orders.ix_order_delivery_failed;
CREATE INDEX ix_order_failed_unanswered ON orders.customer_order (delivery_failed_at)
    WHERE status = 'delivery_failed' AND NOT retry_requested;
CREATE INDEX ix_order_awaiting_return ON orders.customer_order (pharmacy_id) WHERE awaiting_return;

ALTER TABLE delivery.job ADD COLUMN returned_at timestamptz;
CREATE INDEX ix_job_rider_returning ON delivery.job (rider_id) WHERE status = 'failed' AND returned_at IS NULL;
