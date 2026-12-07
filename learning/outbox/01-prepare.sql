CREATE SCHEMA IF NOT EXISTS lab_outbox;
CREATE TABLE IF NOT EXISTS lab_outbox.operations (
  operation_id uuid PRIMARY KEY,
  status text NOT NULL CHECK(status='Submitted')
);
CREATE TABLE IF NOT EXISTS lab_outbox.outbox (
  event_id uuid PRIMARY KEY,
  operation_id uuid NOT NULL REFERENCES lab_outbox.operations(operation_id),
  payload jsonb NOT NULL CHECK(payload->>'type' IS NOT NULL AND payload->>'type'='OrderSubmitted')
);
-- These tables are controlled transport fixtures, not an AWS queue implementation.
CREATE TABLE IF NOT EXISTS lab_outbox.deliveries (
  delivery_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  event_id uuid NOT NULL,
  payload jsonb NOT NULL
);
CREATE TABLE IF NOT EXISTS lab_outbox.inbox (event_id uuid PRIMARY KEY);
CREATE TABLE IF NOT EXISTS lab_outbox.effects (event_id uuid PRIMARY KEY, completed boolean NOT NULL);
