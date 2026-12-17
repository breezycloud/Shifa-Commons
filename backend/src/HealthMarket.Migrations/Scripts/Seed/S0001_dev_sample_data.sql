-- FICTIONAL sample data for development and demos only. Never load into production.
-- Pharmacies, people and licence numbers below are invented.
INSERT INTO identity.app_user (id, phone_e164, full_name) VALUES
    ('0190a000-0000-7000-8000-000000000001', '+2348000000001', 'Dev Admin'),
    ('0190a000-0000-7000-8000-000000000002', '+2348000000002', 'Dev Pharmacist (Wuse Care)'),
    ('0190a000-0000-7000-8000-000000000003', '+2348000000003', 'Dev Customer');

INSERT INTO identity.user_role (user_id, role) VALUES
    ('0190a000-0000-7000-8000-000000000001', 'admin'),
    ('0190a000-0000-7000-8000-000000000003', 'customer');

INSERT INTO pharmacy.pharmacy (id, name, cac_number, pcn_premises_licence, superintendent_name, superintendent_pcn_no,
                               phone_e164, address_line, area, region_id, location, is_open_24h, status, owner_user_id, approved_at)
SELECT p.id::uuid, p.name, p.cac, p.pcn, p.supt, p.supt_no, p.phone, p.addr, p.area, r.id,
       ST_SetSRID(ST_MakePoint(p.lng, p.lat), 4326)::geography, p.h24, 'active',
       '0190a000-0000-7000-8000-000000000002', now()
FROM geo.region r,
     (VALUES
      ('0190a001-0000-7000-8000-000000000001', 'Wuse Care Pharmacy',        'RC000101', 'PCN-FCT-DEV-0101', 'Pharm. A. Dev', 'PCN-DEV-1', '+2348000000101', '12 Aminu Kano Crescent', 'Wuse II',  9.0781, 7.4712, true),
      ('0190a001-0000-7000-8000-000000000002', 'Jabi Lakeside Pharmacy',    'RC000102', 'PCN-FCT-DEV-0102', 'Pharm. B. Dev', 'PCN-DEV-2', '+2348000000102', 'Jabi Lake Road',         'Jabi',     9.0662, 7.4241, false),
      ('0190a001-0000-7000-8000-000000000003', 'Garki Central Pharmacy',    'RC000103', 'PCN-FCT-DEV-0103', 'Pharm. C. Dev', 'PCN-DEV-3', '+2348000000103', 'Area 11, Garki',         'Garki',    9.0312, 7.4885, false),
      ('0190a001-0000-7000-8000-000000000004', 'Maitama Wellness Pharmacy', 'RC000104', 'PCN-FCT-DEV-0104', 'Pharm. D. Dev', 'PCN-DEV-4', '+2348000000104', 'Gana Street, Maitama',   'Maitama',  9.0871, 7.4950, true),
      ('0190a001-0000-7000-8000-000000000005', 'Gwarinpa Family Pharmacy',  'RC000105', 'PCN-FCT-DEV-0105', 'Pharm. E. Dev', 'PCN-DEV-5', '+2348000000105', '3rd Avenue, Gwarinpa',   'Gwarinpa', 9.1095, 7.4062, false)
     ) AS p(id, name, cac, pcn, supt, supt_no, phone, addr, area, lat, lng, h24)
WHERE r.code = 'NG-FC-ABJ';

INSERT INTO identity.user_role (user_id, role, partner_kind, partner_id) VALUES
    ('0190a000-0000-7000-8000-000000000002', 'pharmacist', 'pharmacy', '0190a001-0000-7000-8000-000000000001');

INSERT INTO catalogue.product (id, category_id, generic_name, brand_name, strength, dosage_form, pack_size, rx_required, description)
SELECT p.id::uuid, c.id, p.generic, p.brand, p.strength, p.form, p.pack, p.rx, p.descr
FROM (VALUES
  ('0190a002-0000-7000-8000-000000000001', 'pain-fever',     'Paracetamol',                 NULL, '500mg', 'tablet',  '100X', false, 'Relieves mild to moderate pain and fever.'),
  ('0190a002-0000-7000-8000-000000000002', 'pain-fever',     'Ibuprofen',                   NULL, '400mg', 'tablet',  '24X',  false, 'Anti-inflammatory pain relief.'),
  ('0190a002-0000-7000-8000-000000000003', 'malaria',        'Artemether/Lumefantrine',     NULL, '80/480mg', 'tablet', '6X', false, 'Treatment of uncomplicated malaria. Confirm with a test where possible.'),
  ('0190a002-0000-7000-8000-000000000004', 'antibiotics',    'Amoxicillin',                 NULL, '500mg', 'capsule', '21X',  true,  'Antibiotic. Prescription only.'),
  ('0190a002-0000-7000-8000-000000000005', 'antibiotics',    'Ciprofloxacin',               NULL, '500mg', 'tablet',  '10X',  true,  'Antibiotic. Prescription only.'),
  ('0190a002-0000-7000-8000-000000000006', 'blood-pressure', 'Amlodipine',                  NULL, '5mg',   'tablet',  '28X',  true,  'Treats high blood pressure. Prescription only.'),
  ('0190a002-0000-7000-8000-000000000007', 'blood-pressure', 'Lisinopril',                  NULL, '10mg',  'tablet',  '28X',  true,  'Treats high blood pressure. Prescription only.'),
  ('0190a002-0000-7000-8000-000000000008', 'diabetes',       'Metformin',                   NULL, '500mg', 'tablet',  '56X',  true,  'Type 2 diabetes. Prescription only.'),
  ('0190a002-0000-7000-8000-000000000009', 'vitamins',       'Women Multivitamin',          NULL, NULL,    'capsule', '30X',  false, 'Daily multivitamin with iron, folate, B-complex and zinc.'),
  ('0190a002-0000-7000-8000-000000000010', 'vitamins',       'Calcium + Vitamin D3',        NULL, '600mg/400IU', 'capsule', '60X', false, 'Supports bone and teeth health.'),
  ('0190a002-0000-7000-8000-000000000011', 'vitamins',       'Vitamin C',                   NULL, '1000mg','tablet',  '20X',  false, 'Immune support.'),
  ('0190a002-0000-7000-8000-000000000012', 'stomach',        'Oral Rehydration Salts',      NULL, NULL,    'sachet',  '10X',  false, 'Replaces fluids lost through diarrhoea.'),
  ('0190a002-0000-7000-8000-000000000013', 'cough-cold',     'Loratadine',                  NULL, '10mg',  'tablet',  '10X',  false, 'Non-drowsy allergy relief.'),
  ('0190a002-0000-7000-8000-000000000014', 'mother-baby',    'Folic Acid',                  NULL, '5mg',   'tablet',  '30X',  false, 'Pregnancy and anaemia support.'),
  ('0190a002-0000-7000-8000-000000000015', 'stomach',        'Omeprazole',                  NULL, '20mg',  'capsule', '28X',  false, 'Reduces stomach acid.')
) AS p(id, cat, generic, brand, strength, form, pack, rx, descr)
JOIN catalogue.category c ON c.slug = p.cat;

-- Every pharmacy stocks most products at slightly different prices.
INSERT INTO pharmacy.listing (pharmacy_id, product_id, price_kobo, stock_qty, expires_on)
SELECT ph.id, pr.id,
       (base.kobo * (1 + (row_number() OVER (PARTITION BY pr.id ORDER BY ph.id) - 1) * 0.04))::bigint,
       CASE WHEN (abs(hashtext(ph.id::text || pr.id::text)) % 7) = 0 THEN 0 ELSE 20 + abs(hashtext(pr.id::text || ph.id::text)) % 80 END,
       (current_date + 400)
FROM pharmacy.pharmacy ph
CROSS JOIN catalogue.product pr
JOIN (VALUES ('Paracetamol', 150000), ('Ibuprofen', 120000), ('Artemether/Lumefantrine', 350000), ('Amoxicillin', 280000),
             ('Ciprofloxacin', 320000), ('Amlodipine', 280000), ('Lisinopril', 300000), ('Metformin', 260000),
             ('Women Multivitamin', 1120000), ('Calcium + Vitamin D3', 790000), ('Vitamin C', 180000),
             ('Oral Rehydration Salts', 90000), ('Loratadine', 110000), ('Folic Acid', 60000), ('Omeprazole', 240000)
     ) AS base(name, kobo) ON base.name = pr.generic_name;

INSERT INTO consult.doctor (user_id, full_name, specialty, mdcn_folio, mdcn_verified_at, facility, languages, fee_kobo, status, region_id)
SELECT d.uid::uuid, d.name, d.spec, d.folio, now(), d.fac, d.langs::text[], d.fee, 'active', r.id
FROM geo.region r,
     (VALUES ('0190a000-0000-7000-8000-000000000011', 'Dr. Dev One',   'General Practice', 'MDCN-DEV-0001', 'Sample Clinic, Garki', '{en,ha}', 800000),
             ('0190a000-0000-7000-8000-000000000012', 'Dr. Dev Two',   'Cardiology',       'MDCN-DEV-0002', 'Sample Hospital, Wuse', '{en,ig}', 1500000),
             ('0190a000-0000-7000-8000-000000000013', 'Dr. Dev Three', 'Paediatrics',      'MDCN-DEV-0003', 'Sample Clinic, Apo',   '{en,yo}', 1000000)
     ) AS d(uid, name, spec, folio, fac, langs, fee)
WHERE r.code = 'NG-FC-ABJ';

INSERT INTO lab.lab (id, name, mlscn_licence, address_line, region_id, location, status)
SELECT '0190a003-0000-7000-8000-000000000001', 'Sample Diagnostics Wuse', 'MLSCN-DEV-0001', 'Adetokunbo Ademola Crescent', id,
       ST_SetSRID(ST_MakePoint(7.4760, 9.0790), 4326)::geography, 'active'
FROM geo.region WHERE code = 'NG-FC-ABJ';

INSERT INTO lab.test (lab_id, name, sample_type, fasting_hours, turnaround_hours, price_kobo, is_package) VALUES
    ('0190a003-0000-7000-8000-000000000001', 'Malaria + Typhoid',   'blood', 0,  24, 950000,  true),
    ('0190a003-0000-7000-8000-000000000001', 'Full Blood Count',    'blood', 0,  24, 700000,  false),
    ('0190a003-0000-7000-8000-000000000001', 'HbA1c',               'blood', 0,  24, 1200000, false),
    ('0190a003-0000-7000-8000-000000000001', 'Lipid Profile',       'blood', 10, 24, 1050000, false),
    ('0190a003-0000-7000-8000-000000000001', 'Full Body Check',     'blood', 8,  48, 4500000, true);
