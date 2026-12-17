CREATE SCHEMA IF NOT EXISTS orders;

-- Not partitioned at launch (~1M rows/year). Partition by created_at once it passes ~50M rows.
CREATE TABLE orders.customer_order (
    id                uuid PRIMARY KEY,
    customer_id       uuid   NOT NULL,
    pharmacy_id       uuid   NOT NULL,
    status            text   NOT NULL CHECK (status IN (
                          'pending_payment', 'placed', 'accepted', 'rejected', 'preparing', 'ready',
                          'out_for_delivery', 'delivered', 'completed', 'cancelled', 'expired', 'disputed')),
    fulfilment        text   NOT NULL CHECK (fulfilment IN ('delivery', 'pickup')),
    delivery_address  jsonb,             -- snapshot at order time
    rx_id             uuid,
    subtotal_kobo     bigint NOT NULL CHECK (subtotal_kobo >= 0),
    delivery_kobo     bigint NOT NULL CHECK (delivery_kobo >= 0),
    service_fee_kobo  bigint NOT NULL CHECK (service_fee_kobo >= 0),
    total_kobo        bigint GENERATED ALWAYS AS (subtotal_kobo + delivery_kobo + service_fee_kobo) STORED,
    pickup_code       char(4) NOT NULL,
    cancel_reason     text,
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now()
);
-- Customer order history, keyset paginated.
CREATE INDEX ix_order_customer_recent ON orders.customer_order (customer_id, created_at DESC, id DESC);
-- Pharmacy work queue: only open orders.
CREATE INDEX ix_order_pharmacy_open ON orders.customer_order (pharmacy_id, created_at)
    WHERE status IN ('placed', 'accepted', 'preparing', 'ready');
-- Expiry sweep of unpaid orders.
CREATE INDEX ix_order_pending_payment ON orders.customer_order (created_at) WHERE status = 'pending_payment';

CREATE TABLE orders.order_item (
    order_id         uuid   NOT NULL REFERENCES orders.customer_order (id) ON DELETE CASCADE,
    product_id       uuid   NOT NULL,
    product_name     text   NOT NULL,
    unit_price_kobo  bigint NOT NULL CHECK (unit_price_kobo > 0),
    qty              int    NOT NULL CHECK (qty BETWEEN 1 AND 100),
    rx_required      boolean NOT NULL,
    PRIMARY KEY (order_id, product_id)
);

CREATE TABLE orders.status_history (
    order_id   uuid NOT NULL REFERENCES orders.customer_order (id) ON DELETE CASCADE,
    from_status text,
    to_status  text NOT NULL,
    actor_id   uuid,
    note       text,
    at         timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_status_history_order ON orders.status_history (order_id, at);
