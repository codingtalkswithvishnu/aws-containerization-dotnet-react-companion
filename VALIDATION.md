# Validation status

This companion distinguishes source checks, native execution, container execution and live AWS behavior.

The prepared source has passed twenty .NET domain/HTTP/signed-token tests and twenty-eight actual PostgreSQL checks, including the optional outbox/inbox lab, bounded DataTool copy/refusal integration and explicit empty/seeded target-only bootstrap checks. Customer/staff builds, dependency audit, the reusable native browser journey and CloudFormation linting have passed. Kubernetes examples have passed strict schema validation; fixed versus autoscaled replica rendering has also been checked. Exact release evidence is maintained with the book; hosted workflow results apply only to their checked commit.

The authoring workstation has no Docker or Podman runtime installed. Native checks therefore do not claim workstation container-engine execution. Hosted Docker and Linux rootless Podman builds and Compose/HTTP checks passed at commit `9d8035bb2b357b145deecbb175bdd82b9fd771ef` ([completed run](https://github.com/codingtalkswithvishnu/aws-containerization-dotnet-react-companion/actions/runs/47895387299)). That run also passed nineteen native tests, twenty-two PostgreSQL checks, frontend build/audit, native browser acceptance and infrastructure checks. Inspect the workflow for any later revision before extending that result to changed behavior.

The additional offline preparation helpers have locally passed template generation/lint, wrong-digest refusal, overwrite refusal and required-parameter matching checks. Their policy fixture was synthetic, not evidence that a real controller policy was deployed or exercised.

No AWS deployment, live Cognito sign-in, real model invocation, alert delivery, database failover or multi-cloud failover has been performed for this status record. CloudFormation and pipeline files are reviewable implementation artifacts with stated prerequisites, not evidence that a live environment exists.

Native PostgreSQL tests use a dedicated disposable loopback PostgreSQL instance. Their migration fixture also initializes cluster-wide roles, so a separate database name alone is not the complete isolation boundary. Browser tests use the Development identity and memory-store checkpoint. They do not establish production identity or durable browser-to-cloud behavior.

The subsequent technical correction uses staff-authorized partial product edits: reviewed text preserves newer price/availability, and independent SQL field edits do not overwrite one another. Native HTTP, actual PostgreSQL and the browser journey passed locally. Read-only application roots and non-root temporary-volume permissions are now also exercised by the container workflow, including a separate retained-monolith image. Inspect the completed run for the revision before claiming these later image checks passed.
