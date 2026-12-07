-- Local inherited fixture extension. Apply target-schema.sql first.
CREATE SCHEMA IF NOT EXISTS legacy;
CREATE TABLE IF NOT EXISTS legacy.products (LIKE catalog.products INCLUDING ALL);
CREATE TABLE IF NOT EXISTS legacy.orders (LIKE orders.purchases INCLUDING ALL);
-- Expansion time is not a recovered historical acceptance timestamp.
ALTER TABLE legacy.orders ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP;
ALTER TABLE legacy.orders ADD COLUMN IF NOT EXISTS updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP;
INSERT INTO legacy.products VALUES ('NOTEBOOK-01','Everyday notebook',250,true,'An unruled paper notebook.') ON CONFLICT DO NOTHING;
