CREATE SCHEMA IF NOT EXISTS rx;

CREATE TABLE rx.prescription (
    id                  uuid PRIMARY KEY DEFAULT uuidv7(),
    patient_id          uuid NOT NULL,
    status              text NOT NULL DEFAULT 'uploaded' CHECK (status IN (
                            'uploaded', 'in_review', 'needs_clarification', 'approved', 'rejected', 'expired')),
    file_key            text NOT NULL,           -- object key; the object itself is AES-GCM encrypted
    content_type        text NOT NULL,
    pharmacy_id         uuid,                    -- pharmacy asked to review (optional)
    patient_note        text,
    prescriber_name     text,
    prescriber_licence  text,                    -- MDCN folio
    facility            text,
    issued_on           date,
    valid_until         date,
    refills_allowed     smallint NOT NULL DEFAULT 0 CHECK (refills_allowed >= 0),
    refills_used        smallint NOT NULL DEFAULT 0 CHECK (refills_used >= 0),
    reviewed_by         uuid,
    reviewed_at         timestamptz,
    review_reason       text,
    created_at          timestamptz NOT NULL DEFAULT now(),
    CHECK (status <> 'approved' OR (valid_until IS NOT NULL AND reviewed_by IS NOT NULL))
);
CREATE INDEX ix_rx_patient_recent ON rx.prescription (patient_id, created_at DESC);
CREATE INDEX ix_rx_review_queue   ON rx.prescription (pharmacy_id, created_at) WHERE status IN ('uploaded', 'in_review');

CREATE TABLE rx.prescription_item (
    prescription_id  uuid NOT NULL REFERENCES rx.prescription (id) ON DELETE CASCADE,
    line             smallint NOT NULL,
    product_id       uuid,
    written_name     text NOT NULL,
    dosage           text,
    quantity         int,
    PRIMARY KEY (prescription_id, line)
);

-- One row per order that consumed a fill. Makes fill counting idempotent under event redelivery.
CREATE TABLE rx.prescription_fill (
    prescription_id  uuid NOT NULL REFERENCES rx.prescription (id) ON DELETE CASCADE,
    order_id         uuid NOT NULL,
    filled_at        timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (prescription_id, order_id)
);
CREATE INDEX ix_rx_expiring ON rx.prescription (valid_until) WHERE status = 'approved';
