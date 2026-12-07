-- Target-owned tables. No legacy schema, seed or runtime credentials.
CREATE SCHEMA IF NOT EXISTS catalog;
CREATE SCHEMA IF NOT EXISTS orders;
CREATE TABLE IF NOT EXISTS catalog.products (
 sku text PRIMARY KEY, name text NOT NULL, price_cents integer NOT NULL CHECK(price_cents BETWEEN 1 AND 1000000),
 available boolean NOT NULL, description text NOT NULL
);
CREATE TABLE IF NOT EXISTS orders.purchases (
 id uuid PRIMARY KEY, owner text NOT NULL, request_key text NOT NULL, fingerprint text NOT NULL,
 sku text NOT NULL, product_name text NOT NULL, unit_price_cents integer NOT NULL CHECK(unit_price_cents>0),
 quantity integer NOT NULL CHECK(quantity BETWEEN 1 AND 50), status text NOT NULL CHECK(status IN ('Submitted','Accepted','Dispatched','Cancelled')),
 version integer NOT NULL CHECK(version>0),
 created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
 updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
 UNIQUE(owner,request_key)
);
ALTER TABLE orders.purchases ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP;
ALTER TABLE orders.purchases ADD COLUMN IF NOT EXISTS updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP;
CREATE INDEX IF NOT EXISTS orders_status_created ON orders.purchases(status,created_at);
-- No cross-service foreign key: an accepted order retains its product snapshot.
