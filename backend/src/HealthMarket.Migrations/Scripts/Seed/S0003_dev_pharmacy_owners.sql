-- FICTIONAL sample data for development and demos only. Never load into production.
-- S0001 named the Wuse Care pharmacist as the owner of every sample pharmacy without granting any
-- owner role. Give each sample pharmacy its own superintendent account, and make the Wuse Care
-- pharmacist that pharmacy's owner (owner screens: staff and earnings).
INSERT INTO identity.app_user (id, phone_e164, full_name) VALUES
    ('0190a000-0000-7000-8000-000000000102', '+2348000000102', 'Pharm. B. Dev (Jabi Lakeside)'),
    ('0190a000-0000-7000-8000-000000000103', '+2348000000103', 'Pharm. C. Dev (Garki Central)'),
    ('0190a000-0000-7000-8000-000000000104', '+2348000000104', 'Pharm. D. Dev (Maitama Wellness)'),
    ('0190a000-0000-7000-8000-000000000105', '+2348000000105', 'Pharm. E. Dev (Gwarinpa Family)')
ON CONFLICT DO NOTHING;

UPDATE pharmacy.pharmacy p SET owner_user_id = o.owner
FROM (VALUES ('0190a001-0000-7000-8000-000000000002'::uuid, '0190a000-0000-7000-8000-000000000102'::uuid),
             ('0190a001-0000-7000-8000-000000000003'::uuid, '0190a000-0000-7000-8000-000000000103'::uuid),
             ('0190a001-0000-7000-8000-000000000004'::uuid, '0190a000-0000-7000-8000-000000000104'::uuid),
             ('0190a001-0000-7000-8000-000000000005'::uuid, '0190a000-0000-7000-8000-000000000105'::uuid)) AS o(id, owner)
WHERE p.id = o.id AND p.owner_user_id = '0190a000-0000-7000-8000-000000000002';

INSERT INTO identity.user_role (user_id, role, partner_kind, partner_id) VALUES
    ('0190a000-0000-7000-8000-000000000002', 'pharmacy_owner', 'pharmacy', '0190a001-0000-7000-8000-000000000001'),
    ('0190a000-0000-7000-8000-000000000102', 'pharmacy_owner', 'pharmacy', '0190a001-0000-7000-8000-000000000002'),
    ('0190a000-0000-7000-8000-000000000103', 'pharmacy_owner', 'pharmacy', '0190a001-0000-7000-8000-000000000003'),
    ('0190a000-0000-7000-8000-000000000104', 'pharmacy_owner', 'pharmacy', '0190a001-0000-7000-8000-000000000004'),
    ('0190a000-0000-7000-8000-000000000105', 'pharmacy_owner', 'pharmacy', '0190a001-0000-7000-8000-000000000005')
ON CONFLICT DO NOTHING;
