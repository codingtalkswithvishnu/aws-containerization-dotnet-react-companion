# Validation status

This companion distinguishes source checks, native execution, container execution and live AWS behavior.

The prepared source has passed eighteen .NET domain/HTTP/signed-token tests, twelve native PostgreSQL checks, customer/staff frontend builds, a clean npm dependency audit, a seven-check browser journey and CloudFormation linting. The rendered baseline and platform/autoscaling example validate against Kubernetes schemas. Exact current release evidence is maintained with the book; hosted workflow results apply only to their checked commit.

The authoring workstation has no Docker or Podman runtime installed. Native checks therefore do not claim local container-engine execution. The repository workflow includes real container builds and a Compose smoke test; inspect its actual completed run before treating that route as verified.

No AWS deployment, live Cognito sign-in, real model invocation, alert delivery, database failover or multi-cloud failover has been performed for this status record. CloudFormation and pipeline files are reviewable implementation artifacts with stated prerequisites, not evidence that a live environment exists.

Native PostgreSQL tests use a disposable loopback database. Browser tests use the Development identity and memory-store checkpoint. They do not establish production identity or durable browser-to-cloud behavior.
