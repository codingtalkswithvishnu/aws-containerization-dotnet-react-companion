# Everyday Shop: .NET and React containerization companion

This synthetic learning application accompanies **Containerization on AWS** by Vishnu VG. Start with a runnable monolith, extract Catalog and Orders, build separate backend and frontend images, and inspect alternative ECS/Fargate and EKS deployments. No payments or real customer data are included.

## Requirements and first checkpoint

Use the .NET SDK specified in `global.json`, a supported Node.js 24 installation, and PostgreSQL 17 with its current supported servicing release for durable exercises. `frontends/package-lock.json` and NuGet lock files retain dependency resolutions. The native memory checkpoint does not require PostgreSQL.

From this directory:

```bash
dotnet test tests/Shop.Tests/Shop.Tests.csproj
ASPNETCORE_ENVIRONMENT=Development DemoAuth=true MemoryStore=true Drafts__Mode=Local \
  dotnet run --project src/Shop.Legacy --urls http://127.0.0.1:5080
```

In `frontends`, run `npm ci`, then `npm run dev:customer` and `npm run dev:staff` in separate terminals. Open `http://127.0.0.1:3001/` and `http://127.0.0.1:3002/staff/`. Submit an order, accept and dispatch it as staff, then refresh the customer view. Change the synthetic customer identity to confirm owner-scoped reads. Local identity headers and memory storage are refused outside Development.

`Drafts__Mode=Local` enables a deterministic description-draft double. It performs no model inference. Drafting is disabled when no mode is selected. Real Bedrock mode requires an approved model, workload identity and configuration; generated text must be reviewed before a separate authorized save.

## Projects and checkpoints

`Shop.Legacy` hosts both capabilities. `Shop.Catalog` and `Shop.Orders` are separately deployable hosts. `Shop.Core` owns the small shared domain model; `Shop.Hosting` contains HTTP and data adapters. Shared source does not change a running image until that image is rebuilt and released. Orders stores an accepted product snapshot and does not read Catalog's table directly after extraction.

Use `CatalogUrl` on the legacy host to disable its Catalog API and make its remaining order path call the extracted Catalog. `scripts/local_router.py` supplies a local-only strangler facade. Coexistence and final route files keep destinations reviewable.

The durable path uses `scripts/target-schema.sql`, the local inherited extension `scripts/schema.sql`, and `Shop.DataTool`. Set the administrative connection and three runtime passwords through a protected local environment, then run `dotnet run --project src/Shop.DataTool -- initialize` for the legacy/migration fixture. That leaves target data empty. `initialize-target` also applies the separate target seed for a fresh synthetic target. The Compose stack uses the target fixture at first initialization. Read the book's migration chapter before `copy-catalog` or `copy-orders`: both writers must be stopped, the target must be empty or identical, and the operator must explicitly set `SHOP_WRITERS_STOPPED=true`. The tool refuses conflicting target data. It is a bounded same-database teaching copy, not zero-downtime or cross-cloud replication.

## Local containers

With a working Podman and compatible external Compose provider:

```bash
podman compose -f compose.yaml config
podman compose -f compose.yaml up --build
```

With Docker Desktop/Engine and Compose, use `docker compose` for the same commands. Open Customer at port 8081 and Staff at port 8082 under `/staff/`. The local database password is deliberately synthetic; its shared login is weaker than the separately scoped cloud roles. Application images declare a writable `/tmp` volume for non-root execution, while the application root filesystems are read-only and capabilities are dropped in the Compose check. Named database data persists after ordinary container replacement. Initialization SQL runs only for an empty PostgreSQL data directory; it is not an ongoing migration engine.

Do not add `--volumes` to cleanup until the disposable data is no longer needed. That option changes the retention decision. Inspect the active engine/context and host ports before starting a second local stack.

## AWS preparation and ownership

`scripts/generate_infra.py` generates JSON-form CloudFormation templates. Python needs `scripts/requirements.txt` for the Kubernetes renderer. `infra/cloudformation` separates network, registry, identity, database, ECS/Fargate, EKS platform, pipeline and optional AI access resources. These templates can create chargeable resources if deployed; no deployment is performed by generating or locally linting them.

Select a supported Region, RDS engine version and EKS Kubernetes/add-on versions; confirm the intended account and roles. Provision DNS/certificates, initialize database roles through the separate bootstrap route, and configure real Cognito users and callback URLs. The learning network has one NAT gateway and is not a fully AZ-resilient egress design. Database deletion protection and retained resources require deliberate cleanup.

CloudFormation owns AWS resources. The selected Kubernetes delivery route owns the application's objects. The namespace, database Secrets, ALB controller and other platform prerequisites must be prepared separately before deployment. Do not make CloudFormation, a direct pipeline and Argo CD simultaneously own the same Kubernetes object.

`scripts/prepare_parameters.py TEMPLATE --output PATH` prepares an offline worksheet for required CloudFormation parameters. Replace every placeholder with reviewed target outputs and inspect optional defaults; it refuses to overwrite an existing worksheet. `scripts/prepare_controller_template.py POLICY --sha256 REVIEWED_DIGEST --output PATH` wraps a reviewed version-specific upstream AWS Load Balancer Controller policy in a CloudFormation role/policy/Pod Identity template. Obtain and review the policy for the intended controller release; the helper verifies byte identity, not whether the policy is appropriate. Helm separately owns the controller's Kubernetes installation. Neither helper calls AWS.

Copy `infra/kubernetes/release.example.json` to a reviewed target file and replace all placeholder infrastructure values. Supply approved image digests. Render without making cluster calls:

```bash
python3 scripts/render_kubernetes.py path/to/release.dev.json --output artifacts/rendered.yaml
```

The EKS pipeline template deploys one target environment. Its source connection, target configuration, controllers, namespace and secrets are prerequisites. It runs tests and builds four images, records digests, requires release review, applies manifests and requires post-deployment acceptance. It is not an already-installed multi-account promotion system. The manuscript develops promotion and GitOps alternatives with their separate authority and artifact requirements.

The optional HPA example requires a working resource-metrics API. Set `"autoscaledServices":["catalog"]` in the reviewed release JSON to omit Catalog's fixed replica field, then deliberately transfer any existing field ownership to the HPA. Merely applying both a fixed count and an HPA creates competing scale decisions. The example HPA namespace must match the target.

## Meaningful checks and limits

The reusable native browser journey is in `frontends/tests/journey.spec.js`. With supported .NET/Node tools on PATH, run `npm ci`, `npx playwright install chromium` and `npx playwright test` from `frontends`. The test configuration can start the native legacy API and both Vite applications; CI uses fresh processes. It tests owner-scoped submission and staff dispatch plus the local draft-review screen. Real token, database and container checks remain separate.

`learning/outbox` contains an optional actual-SQL transaction/inbox lab with a controlled delivery fixture. It is separate from baseline event publication and does not simulate AWS delivery permissions or broker guarantees.

`tests/Shop.Tests` exercises domain behavior, real native HTTP, duplicate requests, ownership, staff actions, concurrent versions, separate Catalog calls, dependency failure and signed local access tokens. `tests/Shop.DatabaseChecks` requires an explicitly configured disposable localhost database named `shop_test`; it exercises actual PostgreSQL constraints, snapshots, concurrency and cross-schema refusal. Use a dedicated disposable PostgreSQL instance: the DataTool fixture initializes cluster-wide runtime roles and sets their passwords as well as creating its isolated database. Do not point it at an instance serving other work or at production.

Native checks do not prove a Docker/Podman image ran, a Kubernetes controller reconciled, an IAM grant worked in AWS or a model was invoked. See `VALIDATION.md` for the actual evidence and limitations of the supplied edition.

## Private database preparation

`database-bootstrap.json` defines a manually invoked CodeBuild administration job for the two learning private subnets, pinned to a reviewed 40-character source commit. It reads only the selected admin, Catalog and Orders secrets. Its `initialize-cloud-target` action uses verified TLS to create target tables and scoped runtime logins without a legacy schema/login. Synthetic seeding is opt-in (`SeedSyntheticTarget=true`); the default leaves target data empty. It is not a migration pipeline or a routine delivery stage. Project/source/buildspec/start-override authority is administrative authority; remove or disable that access and its ingress after the approved work. See the book for change-set, start-build and result checks. The route is generated/linted and its database behavior is checked locally, not deployed on AWS.

## Offline ECS release preparation

`python3 scripts/prepare_ecs_release.py ecs-dev.parameters.json release-images.json --output artifacts/ecs-dev.release.parameters.json` merges exactly four private ECR digest references into a reviewed ECS CloudFormation parameter list. It preserves non-image target values, rejects incomplete/tagged images and unknown/duplicate parameters, and refuses to overwrite an output. Review target values and the change set before deployment. It calls no AWS API and is not an ECS pipeline installation. CloudFormation remains the supplied ECS resource owner.

The ECS generator explicitly sets non-blocking `awslogs` delivery and a `25m` buffer per application container. Account for buffer memory and possible record loss; local template checks do not establish live delivery-outage behavior. The pipeline's registry review and final operating acceptance remain manual.
