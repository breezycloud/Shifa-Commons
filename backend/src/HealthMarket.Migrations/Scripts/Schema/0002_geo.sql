-- Expansion-ready geography: country > state > city > zone. Launch data is Abuja (FCT).
CREATE SCHEMA IF NOT EXISTS geo;

CREATE TABLE geo.region (
    id         smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    parent_id  smallint REFERENCES geo.region (id),
    kind       text NOT NULL CHECK (kind IN ('country', 'state', 'city', 'zone')),
    code       text NOT NULL UNIQUE,              -- e.g. NG, NG-FC, NG-FC-ABJ, NG-FC-ABJ-WUSE2
    name       text NOT NULL,
    centre     geography(Point, 4326),
    boundary   geography(MultiPolygon, 4326),
    currency   char(3) NOT NULL DEFAULT 'NGN',
    timezone   text    NOT NULL DEFAULT 'Africa/Lagos',
    emergency_numbers text[] NOT NULL DEFAULT '{}',
    is_live    boolean NOT NULL DEFAULT false
);
CREATE INDEX ix_region_parent   ON geo.region (parent_id);
CREATE INDEX ix_region_boundary ON geo.region USING gist (boundary);
