-- Knowledge base documents. Chunks with embeddings live in assistant.kb_chunk, which the
-- always-run script creates once pgvector is installed on the server.
CREATE SCHEMA IF NOT EXISTS assistant;

CREATE TABLE assistant.kb_document (
    id           uuid PRIMARY KEY DEFAULT uuidv7(),
    title        text NOT NULL,
    source       text NOT NULL,          -- e.g. "FMoH National Malaria Guidelines 2020"
    locale       text NOT NULL DEFAULT 'en-NG',
    version      int  NOT NULL DEFAULT 1,
    status       text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft', 'approved', 'retired')),
    approved_by  uuid,
    approved_at  timestamptz,
    created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE assistant.conversation (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id     uuid NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_conversation_user ON assistant.conversation (user_id, created_at DESC);

CREATE TABLE assistant.message (
    id               bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    conversation_id  uuid NOT NULL REFERENCES assistant.conversation (id) ON DELETE CASCADE,
    role             text NOT NULL CHECK (role IN ('user', 'assistant')),
    content          text NOT NULL,
    red_flag         text,                -- set when the safety layer escalated
    created_at       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_message_conversation ON assistant.message (conversation_id, id);
CREATE INDEX ix_message_red_flag     ON assistant.message (created_at DESC) WHERE red_flag IS NOT NULL;
