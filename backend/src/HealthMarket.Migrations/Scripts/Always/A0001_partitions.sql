-- Runs on every migration: keep monthly partitions three months ahead.
SELECT platform.ensure_monthly_partitions('platform.audit_log', 3);
SELECT platform.ensure_monthly_partitions('payments.ledger_entry', 3);
SELECT platform.ensure_monthly_partitions('delivery.rider_ping', 3);
