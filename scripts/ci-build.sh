#!/usr/bin/env bash
set -euo pipefail
: "${AWS_DEFAULT_REGION:?}" "${REPOSITORY_PREFIX:?}" "${TARGET_CONFIG_PATH:?}"
mkdir -p build-evidence
docker run --rm -v "$PWD:/source" -w /source mcr.microsoft.com/dotnet/sdk:10.0.404 \
  dotnet test tests/Shop.Tests/Shop.Tests.csproj --logger 'trx;LogFileName=ci.trx' --results-directory /source/build-evidence
docker run -d --rm --name shop-ci-postgres -e POSTGRES_USER=shop -e POSTGRES_PASSWORD=synthetic-ci-only \
  -p 127.0.0.1:55439:5432 postgres:17.12-alpine > /dev/null
trap 'docker stop shop-ci-postgres >/dev/null 2>&1 || true' EXIT
ready=false
for attempt in $(seq 1 30); do
  if docker exec shop-ci-postgres pg_isready -U shop >/dev/null 2>&1; then ready=true; break; fi
  sleep 1
done
test "$ready" = true
docker run --rm --network host -v "$PWD:/source" -w /source \
  -e 'SHOP_TEST_CONNECTION=Host=127.0.0.1;Port=55439;Database=shop_test;Username=shop;Password=synthetic-ci-only;Maximum Pool Size=25' \
  mcr.microsoft.com/dotnet/sdk:10.0.404 dotnet run --project tests/Shop.DatabaseChecks > build-evidence/database.txt
account_id=$(aws sts get-caller-identity --query Account --output text)
registry="$account_id.dkr.ecr.$AWS_DEFAULT_REGION.amazonaws.com"
aws ecr get-login-password --region "$AWS_DEFAULT_REGION" | docker login --username AWS --password-stdin "$registry"
release_tag="${CODEBUILD_RESOLVED_SOURCE_VERSION:0:12}-${CODEBUILD_BUILD_NUMBER}"
export REGISTRY="$registry" RELEASE_TAG="$release_tag"
for service in catalog orders customer staff; do
  repository="$REPOSITORY_PREFIX-$service"
  image="$registry/$repository:$release_tag"
  case "$service" in
    catalog) docker build --platform linux/amd64 --build-arg PROJECT=Shop.Catalog -t "$image" . ;;
    orders) docker build --platform linux/amd64 --build-arg PROJECT=Shop.Orders -t "$image" . ;;
    customer) docker build --platform linux/amd64 --build-arg APP=customer --build-arg WEB_PATH=. -t "$image" frontends ;;
    staff) docker build --platform linux/amd64 --build-arg APP=staff --build-arg WEB_PATH=staff -t "$image" frontends ;;
  esac
  docker push "$image"
  digest=$(aws ecr describe-images --repository-name "$repository" --image-ids imageTag="$release_tag" --query 'imageDetails[0].imageDigest' --output text)
  printf '%s\n' "$registry/$repository@$digest" > "build-evidence/$service-image.txt"
done
python3 -m pip install -r scripts/requirements.txt
python3 - <<'PY'
from pathlib import Path
import json,os
images={name:Path('build-evidence',name+'-image.txt').read_text().strip() for name in ['catalog','orders','customer','staff']}
Path('release-images.json').write_text(json.dumps({'images':images},indent=2)+'\n')
configuration=json.loads(Path(os.environ['TARGET_CONFIG_PATH']).read_text());configuration['images']=images
Path('build-evidence/target.json').write_text(json.dumps(configuration,indent=2)+'\n')
PY
python3 scripts/render_kubernetes.py build-evidence/target.json --output rendered.yaml
# Registry scanning must be configured and findings reviewed before the manual gate.
# This script deliberately does not invent a scan result or silently choose an organization's risk threshold.
