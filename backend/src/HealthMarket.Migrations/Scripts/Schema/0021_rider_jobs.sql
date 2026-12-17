-- What the rider reads at the door, and indexes for the rider app's "my jobs" and history.
ALTER TABLE delivery.job
    ADD COLUMN dropoff_line     text,
    ADD COLUMN dropoff_landmark text;

CREATE INDEX ix_job_rider_active  ON delivery.job (rider_id) WHERE status IN ('assigned', 'picked_up');
CREATE INDEX ix_job_rider_history ON delivery.job (rider_id, delivered_at DESC) WHERE status = 'delivered';
