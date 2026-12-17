-- SAMPLE starter public-health guides (loaded as 'draft' so a clinical reviewer approves them before patients see them).
-- Adapted from public WHO / Nigeria FMoH / NCDC primary-care education materials. Review locally before production use.

INSERT INTO assistant.kb_document (id, title, source, locale, status) VALUES
    ('0190a100-0000-7000-8000-000000000001', 'Oral Rehydration Therapy (ORS) for Diarrhoea', 'WHO / Nigeria FMoH Essential Medicines Guide (sample draft)', 'en-NG', 'draft'),
    ('0190a100-0000-7000-8000-000000000002', 'Malaria Danger Signs & Testing Before Treatment', 'FMoH National Malaria Guidelines (sample draft)', 'en-NG', 'draft'),
    ('0190a100-0000-7000-8000-000000000003', 'Fever in Children Under Five', 'WHO IMCI / NPHCDA Primary Health Guide (sample draft)', 'en-NG', 'draft'),
    ('0190a100-0000-7000-8000-000000000004', 'Living With High Blood Pressure (Hypertension)', 'Nigerian Hypertension Society / WHO HEARTS (sample draft)', 'en-NG', 'draft'),
    ('0190a100-0000-7000-8000-000000000005', 'Safe Storage of Medicines & Insulin', 'PCN / NAFDAC Public Health Leaflet (sample draft)', 'en-NG', 'draft')
ON CONFLICT (id) DO NOTHING;

INSERT INTO assistant.kb_section (doc_id, ord, heading, content) VALUES
    ('0190a100-0000-7000-8000-000000000001', 1, 'When and how to use ORS',
     'Low-osmolarity Oral Rehydration Salts (ORS) replace water and salts lost during watery diarrhoea. Dissolve one standard ORS sachet in the exact volume of clean drinking water printed on the pack (usually 1 litre). Give small, frequent sips after every loose stool. Discard unused solution after 24 hours and do not boil ORS after mixing.'),
    ('0190a100-0000-7000-8000-000000000001', 2, 'When to see a clinician urgently',
     'Seek urgent medical care if there is blood in the stool, repeated vomiting so fluids stay down poorly, sunken eyes, extreme thirst, unusual drowsiness, or no wet diaper/urine for 6 hours in a child.'),

    ('0190a100-0000-7000-8000-000000000002', 1, 'Test before treating malaria',
     'Fever, chills, headache, and body aches have many causes including malaria, typhoid, and viral infections. National guidelines recommend confirming malaria with a Rapid Diagnostic Test (RDT) or microscopy before taking antimalarial medicines. A clinician or licensed pharmacist can help arrange testing and review medicines.'),
    ('0190a100-0000-7000-8000-000000000002', 2, 'Severe malaria warning signs',
     'Convulsions, confusion, yellowing of the eyes, inability to drink or sit up, dark urine, or difficulty breathing are emergency danger signs that need immediate hospital care.'),

    ('0190a100-0000-7000-8000-000000000003', 1, 'Checking a child with fever',
     'A fever in a child under 5 should always be assessed promptly by a healthcare worker, especially in infants under 3 months old. Keep the child lightly dressed, offer breastmilk or fluids often, and do not give aspirin or adult medicines to children.'),
    ('0190a100-0000-7000-8000-000000000003', 2, 'Emergency signs in children',
     'Go to the nearest hospital immediately if a child has convulsions/fits, a stiff neck, fast or laboured breathing, cannot wake up or feed, or develops a sudden rash that does not fade when pressed.'),

    ('0190a100-0000-7000-8000-000000000004', 1, 'Consistent blood pressure care',
     'High blood pressure often has no symptoms, so continuing prescribed medicines such as amlodipine at the same time each day is vital even when you feel well. Never stop or double a blood pressure tablet without consulting your doctor or pharmacist. Regular blood pressure checks, reducing salt, and physical activity support treatment.'),
    ('0190a100-0000-7000-8000-000000000004', 2, 'Over-the-counter pain relievers and blood pressure',
     'Some pain relievers such as ibuprofen (NSAIDs) can raise blood pressure or interact with blood pressure and kidney medicines. Ask a pharmacist or doctor before combining painkillers with hypertension medicines.'),

    ('0190a100-0000-7000-8000-000000000005', 1, 'Storing tablets, syrups, and insulin',
     'Keep medicines in their original packs out of direct sunlight, heat, and bathroom humidity. Check NAFDAC registration numbers and expiry dates before use. Unopened insulin must be stored cold (2°C to 8°C, never frozen) and carried in an insulated cold-chain pack during transport.')
ON CONFLICT (doc_id, ord) DO NOTHING;
