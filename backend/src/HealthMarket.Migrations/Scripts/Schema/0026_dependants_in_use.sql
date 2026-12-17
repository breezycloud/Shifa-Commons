-- A booking or order can be for someone the patient cares for. The snapshot (who, relationship, age) is kept on the booking
-- so the doctor, lab or pharmacist reads it without touching identity, and so it survives the dependant being removed.
ALTER TABLE consult.booking ADD COLUMN for_dependant_id uuid, ADD COLUMN for_label text;
ALTER TABLE lab.booking ADD COLUMN for_dependant_id uuid, ADD COLUMN for_label text;
ALTER TABLE orders.customer_order ADD COLUMN for_dependant_id uuid, ADD COLUMN for_label text;
