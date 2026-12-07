# Optional local transaction and inbox lab

This separate synthetic SQL lab demonstrates an atomic state/outbox commit and a consumer receipt/effect transaction. It does not add event publication to the shop's baseline and does not emulate AWS broker delivery guarantees, IAM, retention or dead-letter behavior. The delivery table is a controlled fixture.

Use a disposable local PostgreSQL stack. From the companion root, pass each file through the local container's `psql` client; substitute `docker` for `podman` when using that route:

```bash
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/01-prepare.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/02-commit.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/03-fail-before-commit.sql
```

The third command is EXPECTED TO FAIL; stop there and inspect the rollback rather than treating a nonzero exit as success. Its connection closes with the uncommitted transaction rolled back. Continue deliberately:

```bash
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/04-relay-fixture.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/04-relay-fixture.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/05-consume.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/05-consume.sql
podman compose exec -T database psql -U shop -d shop -v ON_ERROR_STOP=1 < learning/outbox/06-inspect.sql
```

From a fresh lab, expect one committed operation, one outbox obligation, two transport deliveries and one local effect. Repeating consumer execution does not create a second effect. A real external side effect still needs its own idempotency/reconciliation boundary; the SQL inbox alone cannot undo or atomically control another system.

Keep the fixed event/operation identities for a rerun. A fully fresh lab requires an explicit reviewed removal of only the `lab_outbox` schema in the disposable database. Do not reset the real application tables to repair this exercise. The native database-check project also verifies these boundaries against actual PostgreSQL.
