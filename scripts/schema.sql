-- Local synthetic database initialization. Cloud login roles are provisioned separately.
CREATE SCHEMA IF NOT EXISTS legacy;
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
 version integer NOT NULL CHECK(version>0), UNIQUE(owner,request_key)
);
CREATE TABLE IF NOT EXISTS legacy.products (LIKE catalog.products INCLUDING ALL);
CREATE TABLE IF NOT EXISTS legacy.orders (LIKE orders.purchases INCLUDING ALL);
INSERT INTO legacy.products VALUES ('NOTEBOOK-01','Everyday notebook',250,true,'An unruled paper notebook.') ON CONFLICT DO NOTHING;
INSERT INTO catalog.products SELECT * FROM legacy.products ON CONFLICT DO NOTHING;
-- There is deliberately no cross-service foreign key. An order retains a product snapshot.
