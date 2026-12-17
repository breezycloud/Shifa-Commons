-- Which video service a consult's call runs on ('daily' or 'builtin'), fixed when the first participant joins,
-- so both people land in the same call even if the platform admin switches the service in between.
ALTER TABLE consult.booking ADD COLUMN video_provider text CHECK (video_provider IN ('daily', 'builtin'));
