-- Multilingual-safe FTS ('simple') alongside 'english' FTS, plus post-generation guardrail and engine telemetry.
ALTER TABLE assistant.kb_section
    ADD COLUMN IF NOT EXISTS tsv_simple tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('simple', coalesce(heading, '')), 'A') || setweight(to_tsvector('simple', content), 'B')
    ) STORED;

CREATE INDEX IF NOT EXISTS ix_kb_section_tsv_simple ON assistant.kb_section USING gin (tsv_simple);

ALTER TABLE assistant.message
    ADD COLUMN IF NOT EXISTS guardrail_triggered boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS engine_provider text;
