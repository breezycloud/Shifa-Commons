CREATE SCHEMA IF NOT EXISTS consult;

CREATE TABLE consult.doctor (
    id               uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id          uuid NOT NULL UNIQUE,
    full_name        text NOT NULL,
    specialty        text NOT NULL,
    mdcn_folio       text NOT NULL UNIQUE,
    mdcn_verified_at timestamptz,
    facility         text,
    languages        text[] NOT NULL DEFAULT '{en}',
    fee_kobo         bigint NOT NULL CHECK (fee_kobo >= 0),
    bio              text,
    region_id        smallint REFERENCES geo.region (id),
    rating_avg       numeric(2, 1) NOT NULL DEFAULT 0,
    status           text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'active', 'suspended'))
);
CREATE INDEX ix_doctor_specialty_active ON consult.doctor (specialty) WHERE status = 'active';

CREATE TABLE consult.availability (
    doctor_id     uuid NOT NULL REFERENCES consult.doctor (id) ON DELETE CASCADE,
    weekday       smallint NOT NULL CHECK (weekday BETWEEN 0 AND 6),   -- 0 = Sunday
    start_time    time NOT NULL,
    end_time      time NOT NULL CHECK (end_time > start_time),
    slot_minutes  smallint NOT NULL DEFAULT 20,
    PRIMARY KEY (doctor_id, weekday, start_time)
);

CREATE TABLE consult.booking (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    doctor_id   uuid NOT NULL REFERENCES consult.doctor (id),
    patient_id  uuid NOT NULL,
    starts_at   timestamptz NOT NULL,
    ends_at     timestamptz NOT NULL CHECK (ends_at > starts_at),
    mode        text NOT NULL CHECK (mode IN ('chat', 'video', 'in_person')),
    status      text NOT NULL DEFAULT 'pending_payment' CHECK (status IN (
                    'pending_payment', 'confirmed', 'in_progress', 'completed', 'cancelled', 'no_show')),
    fee_kobo    bigint NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    -- The database itself refuses double-booking a doctor.
    CONSTRAINT ex_booking_no_overlap EXCLUDE USING gist (
        doctor_id WITH =, tstzrange(starts_at, ends_at) WITH &&) WHERE (status NOT IN ('cancelled', 'no_show'))
);
CREATE INDEX ix_booking_patient ON consult.booking (patient_id, starts_at DESC);
