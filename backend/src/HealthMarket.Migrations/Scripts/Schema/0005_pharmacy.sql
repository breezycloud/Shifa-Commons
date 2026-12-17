CREATE SCHEMA IF NOT EXISTS pharmacy;

CREATE TABLE pharmacy.pharmacy (
    id                     uuid PRIMARY KEY DEFAULT uuidv7(),
    name                   text NOT NULL,
    cac_number             text NOT NULL,
    pcn_premises_licence   text NOT NULL,
    superintendent_name    text NOT NULL,
    superintendent_pcn_no  text NOT NULL,
    phone_e164             text NOT NULL,
    address_line           text NOT NULL,
    area                   text,
    region_id              smallint NOT NULL REFERENCES geo.region (id),
    location               geography(Point, 4326) NOT NULL,
    opening_hours          jsonb NOT NULL DEFAULT '{}',
    is_open_24h            boolean NOT NULL DEFAULT false,
    status                 text NOT NULL DEFAULT 'pending'
                           CHECK (status IN ('pending', 'active', 'suspended', 'rejected')),
    gateway_subaccount     text,          -- Paystack/Flutterwave split subaccount code
    rating_avg             numeric(2, 1) NOT NULL DEFAULT 0,
    rating_count           int NOT NULL DEFAULT 0,
    owner_user_id          uuid NOT NULL,
    created_at             timestamptz NOT NULL DEFAULT now(),
    approved_at            timestamptz,
    approved_by            uuid
);
CREATE INDEX ix_pharmacy_location_active ON pharmacy.pharmacy USING gist (location) WHERE status = 'active';
CREATE INDEX ix_pharmacy_status_created  ON pharmacy.pharmacy (status, created_at);
CREATE UNIQUE INDEX uq_pharmacy_pcn      ON pharmacy.pharmacy (pcn_premises_licence);

-- A pharmacy's price and stock for a catalogue product. Product id is not an FK on purpose:
-- catalogue is another module; integrity is enforced by the listing endpoint.
CREATE TABLE pharmacy.listing (
    pharmacy_id  uuid   NOT NULL REFERENCES pharmacy.pharmacy (id) ON DELETE CASCADE,
    product_id   uuid   NOT NULL,
    price_kobo   bigint NOT NULL CHECK (price_kobo > 0),
    stock_qty    int    NOT NULL CHECK (stock_qty >= 0),
    expires_on   date,
    updated_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (pharmacy_id, product_id)
);
-- "Who has product X in stock and at what price" without touching the heap (index-only scan).
CREATE INDEX ix_listing_product_instock ON pharmacy.listing (product_id) INCLUDE (pharmacy_id, price_kobo, stock_qty) WHERE stock_qty > 0;
CREATE INDEX ix_listing_expiring        ON pharmacy.listing (pharmacy_id, expires_on) WHERE expires_on IS NOT NULL;
