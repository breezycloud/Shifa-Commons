-- Push notification devices (Firebase Cloud Messaging registration tokens).
CREATE SCHEMA IF NOT EXISTS notify;

CREATE TABLE notify.device (
    token         text PRIMARY KEY CHECK (length(token) BETWEEN 20 AND 4096),
    user_id       uuid NOT NULL,
    platform      text NOT NULL CHECK (platform IN ('android', 'ios', 'web')),
    created_at    timestamptz NOT NULL DEFAULT now(),
    last_seen_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_device_user ON notify.device (user_id);
