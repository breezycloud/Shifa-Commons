CREATE SCHEMA IF NOT EXISTS lab;

CREATE TABLE lab.lab (
    id               uuid PRIMARY KEY DEFAULT uuidv7(),
    name             text NOT NULL,
    mlscn_licence    text NOT NULL UNIQUE,
    address_line     text NOT NULL,
    region_id        smallint NOT NULL REFERENCES geo.region (id),
    location         geography(Point, 4326) NOT NULL,
    home_collection  boolean NOT NULL DEFAULT true,
    status           text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'active', 'suspended'))
);
CREATE INDEX ix_lab_location_active ON lab.lab USING gist (location) WHERE status = 'active';

CREATE TABLE lab.test (
    id                uuid PRIMARY KEY DEFAULT uuidv7(),
    lab_id            uuid NOT NULL REFERENCES lab.lab (id) ON DELETE CASCADE,
    name              text NOT NULL,
    sample_type       text NOT NULL,
    fasting_hours     smallint NOT NULL DEFAULT 0,
    turnaround_hours  smallint NOT NULL,
    price_kobo        bigint NOT NULL CHECK (price_kobo > 0),
    is_package        boolean NOT NULL DEFAULT false,
    is_active         boolean NOT NULL DEFAULT true
);
CREATE INDEX ix_test_name_trgm ON lab.test USING gin (lower(name) gin_trgm_ops) WHERE is_active;
CREATE INDEX ix_test_lab       ON lab.test (lab_id) WHERE is_active;

CREATE TABLE lab.booking (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    patient_id    uuid NOT NULL,
    lab_id        uuid NOT NULL REFERENCES lab.lab (id),
    mode          text NOT NULL CHECK (mode IN ('home', 'walk_in')),
    window_start  timestamptz NOT NULL,
    window_end    timestamptz NOT NULL CHECK (window_end > window_start),
    address       jsonb,
    status        text NOT NULL DEFAULT 'pending_payment' CHECK (status IN (
                      'pending_payment', 'confirmed', 'sample_collected', 'processing', 'results_ready', 'cancelled')),
    total_kobo    bigint NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_lab_booking_patient ON lab.booking (patient_id, created_at DESC);
CREATE INDEX ix_lab_booking_lab_day ON lab.booking (lab_id, window_start) WHERE status IN ('confirmed', 'sample_collected');

CREATE TABLE lab.booking_test (
    booking_id  uuid NOT NULL REFERENCES lab.booking (id) ON DELETE CASCADE,
    test_id     uuid NOT NULL REFERENCES lab.test (id),
    price_kobo  bigint NOT NULL,
    PRIMARY KEY (booking_id, test_id)
);

CREATE TABLE lab.result (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    booking_id    uuid NOT NULL REFERENCES lab.booking (id) ON DELETE CASCADE,
    file_key      text NOT NULL,
    content_type  text NOT NULL,
    uploaded_by   uuid NOT NULL,
    released_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_result_booking ON lab.result (booking_id);
