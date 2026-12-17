-- Runs on every migration and is idempotent: creates the RAG tables once pgvector is
-- available on the server (the docker image includes it; some local installs may not).
DO $do$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector') THEN
        CREATE EXTENSION IF NOT EXISTS vector;
        CREATE TABLE IF NOT EXISTS assistant.kb_chunk (
            id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            doc_id     uuid NOT NULL REFERENCES assistant.kb_document (id) ON DELETE CASCADE,
            ord        int  NOT NULL,
            content    text NOT NULL,
            embedding  vector(1536) NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_kb_chunk_embedding ON assistant.kb_chunk USING hnsw (embedding vector_cosine_ops);
        CREATE INDEX IF NOT EXISTS ix_kb_chunk_doc ON assistant.kb_chunk (doc_id);

        -- Dimension-agnostic embeddings per KB section so deployments can use any local/open-weight
        -- embedding model (384, 768, 1024, or 1536 dims) without schema lock-in.
        CREATE TABLE IF NOT EXISTS assistant.kb_section_embedding (
            section_id bigint PRIMARY KEY REFERENCES assistant.kb_section (id) ON DELETE CASCADE,
            model      text NOT NULL,
            dims       int  NOT NULL CHECK (dims > 0),
            embedding  vector NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX IF NOT EXISTS ix_kb_section_embedding_model ON assistant.kb_section_embedding (model, dims);
    ELSE
        RAISE NOTICE 'pgvector not available: assistant vector tables not created yet.';
    END IF;
END
$do$;
