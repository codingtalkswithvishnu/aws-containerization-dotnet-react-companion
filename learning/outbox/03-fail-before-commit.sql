BEGIN;
INSERT INTO lab_outbox.operations VALUES
 ('10000000-0000-0000-0000-000000000002','Submitted');
DO $$ BEGIN RAISE EXCEPTION 'controlled failure before the publication obligation commits'; END $$;
COMMIT;
