-- Patients see a short welcome once. Accounts that exist already, and accounts operations creates (riders, staff), count as
-- onboarded: the default is "now", and only a brand-new sign-up through the app starts without it.
ALTER TABLE identity.app_user ADD COLUMN onboarded_at timestamptz DEFAULT now();
UPDATE identity.app_user SET onboarded_at = created_at;

-- Licences and identity documents that applicants (pharmacies, labs, doctors) and riders send for verification.
-- The file itself lives in the encrypted file store; this row says whose it is, what it is, and who sent it.
CREATE TABLE platform.applicant_document (
    id           uuid PRIMARY KEY DEFAULT uuidv7(),
    owner_kind   text   NOT NULL CHECK (owner_kind IN ('pharmacy', 'lab', 'doctor', 'rider')),
    owner_id     uuid   NOT NULL,
    doc_kind     text   NOT NULL,
    file_key     text   NOT NULL,
    content_type text   NOT NULL,
    file_name    text   NOT NULL,
    size_bytes   bigint NOT NULL,
    uploaded_by  uuid,
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_applicant_document_owner ON platform.applicant_document (owner_kind, owner_id, created_at DESC);
CREATE INDEX ix_applicant_document_uploader ON platform.applicant_document (uploaded_by) WHERE uploaded_by IS NOT NULL;
