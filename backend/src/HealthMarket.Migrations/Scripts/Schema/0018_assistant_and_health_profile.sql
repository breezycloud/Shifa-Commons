-- AI assistant: full-text retrieval over clinician-approved knowledge, feedback, usage caps.
-- Health profile: encrypted allergies/conditions/medications.

CREATE TABLE assistant.kb_section (
    id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    doc_id    uuid NOT NULL REFERENCES assistant.kb_document (id) ON DELETE CASCADE,
    ord       int  NOT NULL,
    heading   text,
    content   text NOT NULL CHECK (length(content) BETWEEN 1 AND 6000),
    tsv       tsvector GENERATED ALWAYS AS (
                  setweight(to_tsvector('english', coalesce(heading, '')), 'A') || setweight(to_tsvector('english', content), 'B')) STORED,
    UNIQUE (doc_id, ord)
);
CREATE INDEX ix_kb_section_tsv ON assistant.kb_section USING gin (tsv);

ALTER TABLE assistant.kb_document ADD COLUMN retired_at timestamptz;
CREATE INDEX ix_kb_document_status ON assistant.kb_document (status);

ALTER TABLE assistant.message
    ADD COLUMN model          text,
    ADD COLUMN input_tokens   int,
    ADD COLUMN output_tokens  int,
    ADD COLUMN citations      jsonb,
    ADD COLUMN escalated      boolean NOT NULL DEFAULT false;

CREATE TABLE assistant.feedback (
    message_id  bigint PRIMARY KEY REFERENCES assistant.message (id) ON DELETE CASCADE,
    user_id     uuid NOT NULL,
    helpful     boolean NOT NULL,
    comment     text CHECK (length(comment) <= 1000),
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_feedback_unhelpful ON assistant.feedback (created_at DESC) WHERE NOT helpful;

CREATE TABLE assistant.daily_usage (
    user_id        uuid NOT NULL,
    day            date NOT NULL,
    messages       int    NOT NULL DEFAULT 0,
    input_tokens   bigint NOT NULL DEFAULT 0,
    output_tokens  bigint NOT NULL DEFAULT 0,
    PRIMARY KEY (user_id, day)
);

CREATE TABLE identity.health_profile (
    user_id          uuid PRIMARY KEY REFERENCES identity.app_user (id) ON DELETE CASCADE,
    allergies_enc    bytea,
    conditions_enc   bytea,
    medications_enc  bytea,
    blood_group      text CHECK (blood_group IN ('A+', 'A-', 'B+', 'B-', 'AB+', 'AB-', 'O+', 'O-')),
    genotype         text CHECK (genotype IN ('AA', 'AS', 'AC', 'SS', 'SC', 'CC')),
    updated_at       timestamptz NOT NULL DEFAULT now()
);
