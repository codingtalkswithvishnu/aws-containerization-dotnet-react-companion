# Validation status

This companion distinguishes source checks, native execution, container execution and live AWS behavior.

The prepared source has passed twenty .NET domain/HTTP/signed-token tests and twenty-eight actual PostgreSQL checks, including the optional outbox/inbox lab, bounded DataTool copy/refusal integration and explicit empty/seeded target-only bootstrap checks. Customer/staff builds, dependency audit, the reusable native browser journey and CloudFormation linting have passed. Kubernetes examples have passed strict schema validation; fixed versus autoscaled replica rendering has also been checked. Exact release evidence is maintained with the book; hosted workflow results apply only to their checked commit.

The authoring workstation has no Docker or Podman runtime installed. Native checks therefore do not claim workstation container-engine execution. Hosted Docker and Linux rootless Podman builds and Compose/HTTP checks passed at commit `8e8be16e5abafae2d610298d0528fee8cc71c087` ([completed run](https://github.com/codingtalkswithvishnu/aws-containerization-dotnet-react-companion/actions/runs/47906842972)). That run also passed twenty native tests, twenty-eight PostgreSQL checks, frontend build/audit, the native browser journey and infrastructure checks. The container checks exercised read-only application roots, non-root temporary storage and a separate retained-monolith image. Hosted execution applies to that revision; subsequent documentation edits do not claim another runtime result.

The additional offline preparation helpers have locally passed template generation/lint, wrong-digest refusal, overwrite refusal and required-parameter matching checks. Their policy fixture was synthetic, not evidence that a real controller policy was deployed or exercised.

No AWS deployment, live Cognito sign-in, real model invocation, alert delivery, database failover or multi-cloud failover has been performed for this status record. CloudFormation and pipeline files are reviewable implementation artifacts with stated prerequisites, not evidence that a live environment exists.

Native PostgreSQL tests use a dedicated disposable loopback PostgreSQL instance. Their migration fixture also initializes cluster-wide roles, so a separate database name alone is not the complete isolation boundary. Browser tests use the Development identity and memory-store checkpoint. They do not establish production identity or durable browser-to-cloud behavior.

The subsequent technical correction uses staff-authorized partial product edits: reviewed text preserves newer price/availability, and independent SQL field edits do not overwrite one another. Native HTTP, actual PostgreSQL and the browser journey passed locally. Read-only application roots, non-root temporary-volume permissions and the retained-monolith image passed in the linked hosted run.

## Revision checks — 10 December 2026

The revised ECS generator and all four task definitions explicitly select non-blocking awslogs delivery with a 25m buffer. All 14 generated CloudFormation templates passed cfn-lint; regeneration was byte-for-byte stable. Kubernetes rendering and Python/shell syntax checks passed. These are local/static checks, not a delivery-outage or AWS deployment result.

The offline ECS release-preparation helper passed nine functional CLI cases: a complete digest merge retaining target values, refusal to overwrite output, malformed release/images, incomplete images, mutable tags, duplicate/unknown parameters and unreviewed target placeholders. It calls no AWS API.

The existing .NET behavior suite passed 20 tests. A fresh loopback-only disposable PostgreSQL instance passed 28 database/controlled-migration checks. The native browser customer/staff/draft journey passed, frontend builds passed, and npm audit reported zero known vulnerabilities. Local draft evidence remains deterministic; no live model call, AgentCore runtime, SageMaker endpoint, AWS alert delivery, restore or second-cloud failover is claimed.

Earlier hosted Docker/rootless Podman evidence remains separately identified in this file; it must not be represented as a new local container run. The release revision and any new hosted result are recorded with the repository commit and CI run.
