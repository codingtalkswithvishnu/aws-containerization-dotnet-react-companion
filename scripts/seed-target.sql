-- Explicit fixture for a fresh synthetic target. This is not data migration.
INSERT INTO catalog.products VALUES ('NOTEBOOK-01','Everyday notebook',250,true,'An unruled paper notebook.') ON CONFLICT DO NOTHING;
