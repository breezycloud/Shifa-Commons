-- How a person wants to be reached. No row means the defaults: push on, text messages as before (important ones always, the rest when push did not reach).
CREATE TABLE notify.preference (
    user_id    uuid PRIMARY KEY,
    push       boolean     NOT NULL DEFAULT true,
    sms        text        NOT NULL DEFAULT 'all' CHECK (sms IN ('all', 'important', 'off')),
    updated_at timestamptz NOT NULL DEFAULT now()
);
