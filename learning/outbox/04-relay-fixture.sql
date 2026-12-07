-- Run twice to model publication success followed by a lost acknowledgement.
-- The transport identity changes; the business event identity remains stable.
INSERT INTO lab_outbox.deliveries(event_id,payload)
SELECT event_id,payload FROM lab_outbox.outbox;
