-- A rider can report a delivery that could not be completed; the customer then retries or cancels.
ALTER TABLE delivery.job
    ADD COLUMN failed_reason     text CHECK (failed_reason IN ('customer_unreachable', 'customer_refused', 'wrong_address', 'other')),
    ADD COLUMN failed_note       text CHECK (length(failed_note) <= 500),
    ADD COLUMN failed_at         timestamptz,
    ADD COLUMN failed_distance_m integer;   -- rider's last position to the drop-off when reported, for operations review

ALTER TABLE orders.customer_order DROP CONSTRAINT customer_order_status_check;
ALTER TABLE orders.customer_order ADD CONSTRAINT customer_order_status_check CHECK (status IN (
    'pending_payment', 'placed', 'accepted', 'rejected', 'preparing', 'ready', 'out_for_delivery', 'delivery_failed',
    'delivered', 'completed', 'cancelled', 'expired', 'disputed', 'refunded'));

CREATE INDEX ix_order_delivery_failed ON orders.customer_order (updated_at) WHERE status = 'delivery_failed';
