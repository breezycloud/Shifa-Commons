-- Reference data for launch: Abuja (FCT). Safe for every environment.
INSERT INTO geo.region (parent_id, kind, code, name, centre, emergency_numbers, is_live)
VALUES (NULL, 'country', 'NG', 'Nigeria', NULL, '{112}', true);

INSERT INTO geo.region (parent_id, kind, code, name, centre, emergency_numbers, is_live)
SELECT id, 'state', 'NG-FC', 'Federal Capital Territory', NULL, '{112}', true FROM geo.region WHERE code = 'NG';

INSERT INTO geo.region (parent_id, kind, code, name, centre, emergency_numbers, is_live)
SELECT id, 'city', 'NG-FC-ABJ', 'Abuja', ST_SetSRID(ST_MakePoint(7.4951, 9.0579), 4326)::geography, '{112}', true
FROM geo.region WHERE code = 'NG-FC';

INSERT INTO geo.region (parent_id, kind, code, name, centre, is_live)
SELECT c.id, 'zone', z.code, z.name, ST_SetSRID(ST_MakePoint(z.lng, z.lat), 4326)::geography, true
FROM geo.region c,
     (VALUES ('NG-FC-ABJ-WUSE2',   'Wuse II',   9.0765, 7.4700),
             ('NG-FC-ABJ-MAITAMA', 'Maitama',   9.0880, 7.4930),
             ('NG-FC-ABJ-GARKI',   'Garki',     9.0300, 7.4900),
             ('NG-FC-ABJ-ASOKORO', 'Asokoro',   9.0420, 7.5250),
             ('NG-FC-ABJ-JABI',    'Jabi',      9.0670, 7.4230),
             ('NG-FC-ABJ-UTAKO',   'Utako',     9.0700, 7.4400),
             ('NG-FC-ABJ-GWARINPA','Gwarinpa',  9.1100, 7.4050),
             ('NG-FC-ABJ-LIFECAMP','Life Camp', 9.0830, 7.3980),
             ('NG-FC-ABJ-LOKOGOMA','Lokogoma',  8.9850, 7.4600),
             ('NG-FC-ABJ-LUGBE',   'Lugbe',     8.9700, 7.3700),
             ('NG-FC-ABJ-KUBWA',   'Kubwa',     9.1550, 7.3400)) AS z(code, name, lat, lng)
WHERE c.code = 'NG-FC-ABJ';

-- Delivery fee bands for Abuja (placeholder commercial values).
INSERT INTO delivery.fee_band (region_id, max_km, fee_kobo, eta_minutes)
SELECT id, b.max_km, b.fee_kobo, b.eta FROM geo.region,
       (VALUES (3.0, 80000, 25), (6.0, 120000, 35), (10.0, 180000, 45), (20.0, 280000, 70), (40.0, 450000, 110)) AS b(max_km, fee_kobo, eta)
WHERE code = 'NG-FC-ABJ';

-- Default commission (placeholder): 10% pharmacy, 15% labs, 20% consults.
INSERT INTO payments.commission_rule (vendor_kind, rate_bps) VALUES ('pharmacy', 1000), ('lab', 1500), ('doctor', 2000);

INSERT INTO catalogue.category (slug, name, sort) VALUES
    ('pain-fever', 'Pain & fever', 1), ('malaria', 'Malaria', 2), ('antibiotics', 'Antibiotics', 3),
    ('blood-pressure', 'Blood pressure', 4), ('diabetes', 'Diabetes', 5), ('vitamins', 'Vitamins & supplements', 6),
    ('cough-cold', 'Cough & cold', 7), ('stomach', 'Stomach & digestion', 8), ('mother-baby', 'Mother & baby', 9);
