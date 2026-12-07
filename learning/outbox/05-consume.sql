-- One SQL statement atomically claims the inbox receipt and its local effect.
WITH first_receipt AS (
  INSERT INTO lab_outbox.inbox(event_id)
  SELECT DISTINCT event_id FROM lab_outbox.deliveries
  ON CONFLICT DO NOTHING RETURNING event_id
)
INSERT INTO lab_outbox.effects(event_id,completed)
SELECT event_id,true FROM first_receipt;
