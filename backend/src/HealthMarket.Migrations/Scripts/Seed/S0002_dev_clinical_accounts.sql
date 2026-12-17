-- FICTIONAL sample data for development and demos only. Never load into production.
-- S0001 created the sample doctors and lab without sign-in accounts, so nobody could act as them.
-- These accounts sign in with the dev OTP like any other number.
INSERT INTO identity.app_user (id, phone_e164, full_name) VALUES
    ('0190a000-0000-7000-8000-000000000011', '+2348000000011', 'Dr. Dev One'),
    ('0190a000-0000-7000-8000-000000000012', '+2348000000012', 'Dr. Dev Two'),
    ('0190a000-0000-7000-8000-000000000013', '+2348000000013', 'Dr. Dev Three'),
    ('0190a000-0000-7000-8000-000000000021', '+2348000000021', 'Dev Lab Scientist (Sample Diagnostics)')
ON CONFLICT DO NOTHING;

INSERT INTO identity.user_role (user_id, role, partner_kind, partner_id)
SELECT d.user_id, 'doctor', 'doctor', d.id FROM consult.doctor d
WHERE d.user_id IN ('0190a000-0000-7000-8000-000000000011', '0190a000-0000-7000-8000-000000000012', '0190a000-0000-7000-8000-000000000013')
ON CONFLICT DO NOTHING;

UPDATE lab.lab SET owner_user_id = '0190a000-0000-7000-8000-000000000021'
WHERE id = '0190a003-0000-7000-8000-000000000001' AND owner_user_id IS NULL;

INSERT INTO identity.user_role (user_id, role, partner_kind, partner_id) VALUES
    ('0190a000-0000-7000-8000-000000000021', 'lab_staff', 'lab', '0190a003-0000-7000-8000-000000000001')
ON CONFLICT DO NOTHING;

-- Monday to Saturday, 08:00-17:00 Abuja time, 30-minute slots.
INSERT INTO consult.availability (doctor_id, weekday, start_time, end_time, slot_minutes)
SELECT d.id, w.day, '08:00', '17:00', 30
FROM consult.doctor d CROSS JOIN generate_series(1, 6) AS w(day)
WHERE d.user_id IN ('0190a000-0000-7000-8000-000000000011', '0190a000-0000-7000-8000-000000000012', '0190a000-0000-7000-8000-000000000013')
ON CONFLICT DO NOTHING;
