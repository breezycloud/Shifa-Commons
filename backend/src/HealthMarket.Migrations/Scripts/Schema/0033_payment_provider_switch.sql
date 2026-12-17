-- Which payment provider is switched on is chosen by the platform admin at run time, not only in configuration.
CREATE TABLE payments.setting (
    key        text PRIMARY KEY,
    value      text        NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by uuid
);

-- A payout transfer stays with the provider it was started on, even after the admin switches provider,
-- so it is looked up (and never sent twice) where it actually is.
CREATE TABLE payments.payout_transfer (
    reference  text PRIMARY KEY,
    gateway    text        NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
