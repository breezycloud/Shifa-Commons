-- Settings for outside services (SMS, video, assistant) entered by the platform admin in the console. Every value is encrypted with the
-- field key; secrets are only ever shown as their last four characters. A value saved here replaces the server setting; removing it
-- falls back to the server's.
CREATE TABLE platform.integration_setting (
    integration text        NOT NULL,
    field       text        NOT NULL,
    value_enc   bytea       NOT NULL,
    updated_at  timestamptz NOT NULL DEFAULT now(),
    updated_by  uuid,
    PRIMARY KEY (integration, field)
);
