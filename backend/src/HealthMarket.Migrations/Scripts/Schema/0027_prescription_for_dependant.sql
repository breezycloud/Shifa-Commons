-- An uploaded prescription can be for someone the patient cares for. As with orders and bookings, the label (who, relationship, age)
-- is a snapshot the pharmacist reads without touching identity, and it survives the dependant being removed.
ALTER TABLE rx.prescription ADD COLUMN for_dependant_id uuid, ADD COLUMN for_label text;
