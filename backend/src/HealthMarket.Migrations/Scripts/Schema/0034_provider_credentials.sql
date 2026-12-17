-- API keys for the payment providers, entered by the platform admin in the console. Encrypted with the field key; only the last four
-- characters are ever shown again. A key saved here replaces the one in the server's settings; removing it falls back to those.
CREATE TABLE payments.provider_credential (
    provider           text PRIMARY KEY CHECK (provider IN ('paystack', 'flutterwave')),
    secret_enc         bytea       NOT NULL,
    webhook_hash_enc   bytea,
    secret_last4       text        NOT NULL,
    updated_at         timestamptz NOT NULL DEFAULT now(),
    updated_by         uuid
);
