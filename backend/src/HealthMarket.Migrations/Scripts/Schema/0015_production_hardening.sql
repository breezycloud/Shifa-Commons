-- Partition retention, order completion/disputes/ratings.

-- Drops monthly partitions whose whole range ended before (this month - keep_months).
-- Partitions are named <parent>_YYYYMM by platform.ensure_monthly_partitions.
CREATE OR REPLACE FUNCTION platform.drop_partitions_older_than(parent text, keep_months int)
RETURNS int LANGUAGE plpgsql AS $fn$
DECLARE
    cutoff  date := (date_trunc('month', now()) - make_interval(months => keep_months))::date;
    part    record;
    dropped int := 0;
BEGIN
    FOR part IN
        SELECT c.oid::regclass::text AS name, n.nspname AS schema_name, c.relname
        FROM pg_inherits i
        JOIN pg_class c ON c.oid = i.inhrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE i.inhparent = parent::regclass
          AND c.relname ~ '_[0-9]{6}$'
    LOOP
        IF to_date(right(part.relname, 6), 'YYYYMM') + interval '1 month' <= cutoff THEN
            EXECUTE format('ALTER TABLE %s DETACH PARTITION %s', parent, part.name);
            EXECUTE format('DROP TABLE %s', part.name);
            dropped := dropped + 1;
        END IF;
    END LOOP;
    RETURN dropped;
END
$fn$;

-- Disputed orders can end in a refund (goods were delivered, so stock is not restored).
ALTER TABLE orders.customer_order DROP CONSTRAINT customer_order_status_check;
ALTER TABLE orders.customer_order ADD CONSTRAINT customer_order_status_check CHECK (status IN (
    'pending_payment', 'placed', 'accepted', 'rejected', 'preparing', 'ready',
    'out_for_delivery', 'delivered', 'completed', 'cancelled', 'expired', 'disputed', 'refunded'));
CREATE INDEX ix_order_delivered ON orders.customer_order (updated_at) WHERE status = 'delivered';

CREATE TABLE orders.rating (
    order_id     uuid PRIMARY KEY REFERENCES orders.customer_order (id) ON DELETE CASCADE,
    customer_id  uuid NOT NULL,
    pharmacy_id  uuid NOT NULL,
    stars        smallint NOT NULL CHECK (stars BETWEEN 1 AND 5),
    comment      text CHECK (length(comment) <= 1000),
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_rating_pharmacy ON orders.rating (pharmacy_id, created_at DESC);

CREATE TABLE orders.dispute (
    order_id     uuid PRIMARY KEY REFERENCES orders.customer_order (id) ON DELETE CASCADE,
    reason       text NOT NULL CHECK (length(reason) BETWEEN 5 AND 2000),
    resolution   text CHECK (resolution IN ('completed', 'refunded')),
    resolved_by  uuid,
    resolved_at  timestamptz,
    note         text,
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_dispute_open ON orders.dispute (created_at) WHERE resolution IS NULL;

-- Pharmacy keeps its own copy of ratings it has counted, so redelivered events never double-count.
CREATE TABLE pharmacy.rating_event (
    order_id     uuid PRIMARY KEY,
    pharmacy_id  uuid NOT NULL REFERENCES pharmacy.pharmacy (id) ON DELETE CASCADE,
    stars        smallint NOT NULL,
    counted_at   timestamptz NOT NULL DEFAULT now()
);

-- Outbox: remember which handlers already succeeded for a message, so a retry caused by one
-- failing handler does not repeat the others (e.g. a second SMS).
CREATE TABLE platform.outbox_handled (
    outbox_id   bigint NOT NULL REFERENCES platform.outbox (id) ON DELETE CASCADE,
    handler     text   NOT NULL,
    handled_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (outbox_id, handler)
);
