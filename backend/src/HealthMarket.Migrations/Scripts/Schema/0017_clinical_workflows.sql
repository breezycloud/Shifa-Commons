-- Doctor and lab workflows: e-prescriptions, consult chat, reminders, lab onboarding and results.

-- E-prescriptions issued by a doctor during a consult have no uploaded image.
ALTER TABLE rx.prescription
    ALTER COLUMN file_key DROP NOT NULL,
    ALTER COLUMN content_type DROP NOT NULL,
    ADD COLUMN source            text NOT NULL DEFAULT 'upload' CHECK (source IN ('upload', 'e_prescription')),
    ADD COLUMN issuing_doctor_id uuid,
    ADD COLUMN consult_id        uuid,
    ADD CONSTRAINT ck_rx_source_file CHECK ((source = 'upload') = (file_key IS NOT NULL));
CREATE INDEX ix_rx_consult ON rx.prescription (consult_id) WHERE consult_id IS NOT NULL;

ALTER TABLE consult.doctor
    ADD COLUMN created_at  timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN approved_at timestamptz,
    ADD COLUMN approved_by uuid;
CREATE INDEX ix_doctor_pending ON consult.doctor (created_at) WHERE status = 'pending';

ALTER TABLE consult.booking
    ADD COLUMN reason      text CHECK (length(reason) <= 1000),
    ADD COLUMN reminded_at timestamptz;
CREATE INDEX ix_booking_reminder ON consult.booking (starts_at) WHERE status = 'confirmed' AND reminded_at IS NULL;

-- Secure consult chat. Messages are clinical records: never deleted by participants.
CREATE TABLE consult.message (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    booking_id      uuid NOT NULL REFERENCES consult.booking (id) ON DELETE CASCADE,
    sender_user_id  uuid NOT NULL,
    sender_role     text NOT NULL CHECK (sender_role IN ('patient', 'doctor')),
    body            text NOT NULL CHECK (length(body) BETWEEN 1 AND 4000),
    created_at      timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_message_booking ON consult.message (booking_id, id);

ALTER TABLE lab.lab
    ADD COLUMN owner_user_id uuid,
    ADD COLUMN phone_e164    text,
    ADD COLUMN created_at    timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN approved_at   timestamptz,
    ADD COLUMN approved_by   uuid;
CREATE INDEX ix_lab_pending ON lab.lab (created_at) WHERE status = 'pending';

ALTER TABLE lab.test ADD COLUMN updated_at timestamptz NOT NULL DEFAULT now();
ALTER TABLE lab.booking ADD COLUMN reminded_at timestamptz;

ALTER TABLE delivery.rider
    ADD COLUMN status     text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'suspended')),
    ADD COLUMN created_at timestamptz NOT NULL DEFAULT now();
