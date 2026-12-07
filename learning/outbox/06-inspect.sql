SELECT (SELECT count(*) FROM lab_outbox.operations) AS committed_operations,
       (SELECT count(*) FROM lab_outbox.outbox) AS publication_obligations,
       (SELECT count(*) FROM lab_outbox.deliveries) AS transport_deliveries,
       (SELECT count(*) FROM lab_outbox.effects) AS local_effects;
