CREATE SCHEMA IF NOT EXISTS catalogue;

CREATE TABLE catalogue.category (
    id         smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    parent_id  smallint REFERENCES catalogue.category (id),
    slug       text NOT NULL UNIQUE,
    name       text NOT NULL,
    sort       smallint NOT NULL DEFAULT 0
);

-- Master catalogue, deduplicated. Pharmacies attach price/stock via pharmacy.listing.
CREATE TABLE catalogue.product (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    category_id   smallint REFERENCES catalogue.category (id),
    generic_name  text NOT NULL,
    brand_name    text,
    strength      text,
    dosage_form   text,              -- tablet, capsule, syrup, injection
    pack_size     text,              -- 30X, 100ml
    description   text,
    nafdac_no     text,
    rx_required   boolean NOT NULL DEFAULT false,
    cold_chain    boolean NOT NULL DEFAULT false,
    image_url     text,
    is_active     boolean NOT NULL DEFAULT true,
    created_at    timestamptz NOT NULL DEFAULT now(),
    search_text   text GENERATED ALWAYS AS (
        lower(coalesce(brand_name, '') || ' ' || generic_name || ' ' || coalesce(strength, ''))) STORED
);
-- Typo-tolerant search ("paracetmol") via trigram similarity.
CREATE INDEX ix_product_search_trgm ON catalogue.product USING gin (search_text gin_trgm_ops) WHERE is_active;
CREATE INDEX ix_product_category    ON catalogue.product (category_id) WHERE is_active;
CREATE UNIQUE INDEX uq_product_nafdac ON catalogue.product (nafdac_no) WHERE nafdac_no IS NOT NULL;
