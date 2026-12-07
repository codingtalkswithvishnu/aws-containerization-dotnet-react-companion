-- Explicit fixture for a fresh synthetic target. Do not mistake seeding for migration.
INSERT INTO catalog.products SELECT * FROM legacy.products ON CONFLICT DO NOTHING;
