CREATE SCHEMA IF NOT EXISTS delivery;

-- Distance bands per city. Fee = fee_kobo of the first band whose max_km >= distance.
CREATE TABLE delivery.fee_band (
    region_id  smallint NOT NULL REFERENCES geo.region (id),
    max_km     numeric(5, 1) NOT NULL,
    fee_kobo   bigint NOT NULL CHECK (fee_kobo >= 0),
    eta_minutes int NOT NULL,
    PRIMARY KEY (region_id, max_km)
);

CREATE TABLE delivery.job (
    id                uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id          uuid NOT NULL UNIQUE,
    pharmacy_id       uuid NOT NULL,
    customer_id       uuid NOT NULL,
    status            text NOT NULL DEFAULT 'pending' CHECK (status IN (
                          'pending', 'assigned', 'picked_up', 'delivered', 'failed', 'cancelled')),
    provider          text NOT NULL DEFAULT 'in_house',   -- in_house | <3pl name>
    provider_ref      text,
    rider_id          uuid,
    pickup            geography(Point, 4326) NOT NULL,
    dropoff           geography(Point, 4326) NOT NULL,
    fee_kobo          bigint NOT NULL,
    cold_chain        boolean NOT NULL DEFAULT false,
    handover_code     char(4) NOT NULL,              -- customer reads it to the rider at the door
    handover_attempts smallint NOT NULL DEFAULT 0,
    created_at        timestamptz NOT NULL DEFAULT now(),
    assigned_at       timestamptz,
    picked_up_at      timestamptz,
    delivered_at      timestamptz
);
CREATE INDEX ix_job_unassigned ON delivery.job USING gist (pickup) WHERE status = 'pending';
CREATE INDEX ix_job_rider      ON delivery.job (rider_id, created_at DESC) WHERE rider_id IS NOT NULL;
CREATE INDEX ix_job_customer   ON delivery.job (customer_id, created_at DESC);

CREATE TABLE delivery.rider (
    user_id        uuid PRIMARY KEY,
    vehicle        text NOT NULL,
    plate          text,
    is_online      boolean NOT NULL DEFAULT false,
    cold_chain     boolean NOT NULL DEFAULT false,
    last_location  geography(Point, 4326),
    last_seen_at   timestamptz
);
CREATE INDEX ix_rider_online ON delivery.rider USING gist (last_location) WHERE is_online;

-- GPS pings; high volume, dropped after 90 days by detaching old partitions.
CREATE TABLE delivery.rider_ping (
    rider_id  uuid NOT NULL,
    job_id    uuid,
    location  geography(Point, 4326) NOT NULL,
    at        timestamptz NOT NULL DEFAULT now()
) PARTITION BY RANGE (at);
CREATE TABLE delivery.rider_ping_default PARTITION OF delivery.rider_ping DEFAULT;
CREATE INDEX ix_ping_job ON delivery.rider_ping (job_id, at DESC);
