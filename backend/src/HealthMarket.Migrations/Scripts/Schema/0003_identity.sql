CREATE SCHEMA IF NOT EXISTS identity;

CREATE TABLE identity.app_user (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    phone_e164     text UNIQUE,
    email          citext UNIQUE,
    full_name      text,
    date_of_birth  date,
    sex            char(1) CHECK (sex IN ('F', 'M', 'X')),
    status         text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'suspended', 'deleted')),
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now(),
    CHECK (phone_e164 IS NOT NULL OR email IS NOT NULL)
);

-- A role, optionally scoped to a partner (pharmacist AT pharmacy X).
CREATE TABLE identity.user_role (
    user_id       uuid NOT NULL REFERENCES identity.app_user (id) ON DELETE CASCADE,
    role          text NOT NULL,
    partner_kind  text CHECK (partner_kind IN ('pharmacy', 'lab', 'doctor')),
    partner_id    uuid,
    granted_at    timestamptz NOT NULL DEFAULT now(),
    granted_by    uuid,
    CONSTRAINT uq_user_role UNIQUE NULLS NOT DISTINCT (user_id, role, partner_kind, partner_id),
    CHECK ((partner_kind IS NULL) = (partner_id IS NULL))
);
CREATE INDEX ix_user_role_partner ON identity.user_role (partner_kind, partner_id) WHERE partner_id IS NOT NULL;

CREATE TABLE identity.otp_challenge (
    id           uuid PRIMARY KEY,
    phone_e164   text        NOT NULL,
    code_hash    bytea       NOT NULL,
    expires_at   timestamptz NOT NULL,
    attempts     smallint    NOT NULL DEFAULT 0,
    consumed_at  timestamptz,
    created_at   timestamptz NOT NULL DEFAULT now()
);
-- "latest live challenge for this phone" and per-phone send throttling
CREATE INDEX ix_otp_phone_recent ON identity.otp_challenge (phone_e164, created_at DESC);

CREATE TABLE identity.refresh_token (
    id           uuid PRIMARY KEY,
    user_id      uuid        NOT NULL REFERENCES identity.app_user (id) ON DELETE CASCADE,
    family_id    uuid        NOT NULL,     -- rotation chain; reuse of a rotated token revokes the family
    token_hash   bytea       NOT NULL UNIQUE,
    expires_at   timestamptz NOT NULL,
    revoked_at   timestamptz,
    replaced_by  uuid,
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_refresh_family ON identity.refresh_token (family_id) WHERE revoked_at IS NULL;
CREATE INDEX ix_refresh_user   ON identity.refresh_token (user_id);

CREATE TABLE identity.address (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id     uuid NOT NULL REFERENCES identity.app_user (id) ON DELETE CASCADE,
    label       text NOT NULL,                 -- Home, Office
    line1       text NOT NULL,
    landmark    text,                          -- Nigerian addresses lean on landmarks
    area        text,
    region_id   smallint REFERENCES geo.region (id),
    location    geography(Point, 4326) NOT NULL,
    is_default  boolean NOT NULL DEFAULT false,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_address_user ON identity.address (user_id);
CREATE UNIQUE INDEX uq_address_default ON identity.address (user_id) WHERE is_default;

CREATE TABLE identity.dependant (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id        uuid NOT NULL REFERENCES identity.app_user (id) ON DELETE CASCADE,
    full_name      text NOT NULL,
    relationship   text NOT NULL,
    date_of_birth  date,
    sex            char(1) CHECK (sex IN ('F', 'M', 'X')),
    created_at     timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_dependant_user ON identity.dependant (user_id);

-- NDPA 2023: every grant or withdrawal is a new row; current state = latest row per purpose.
CREATE TABLE identity.consent (
    user_id   uuid NOT NULL REFERENCES identity.app_user (id) ON DELETE CASCADE,
    purpose   text NOT NULL,      -- health_data_processing, ai_profile_context, marketing, share_with_doctor
    granted   boolean NOT NULL,
    version   text NOT NULL,
    at        timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, purpose, at)
);
