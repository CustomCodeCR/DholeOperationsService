#!/usr/bin/env python3
"""Assert Operations branch pushes deploy automatically, never on PR or feature flags."""
from pathlib import Path
import re

root = Path(__file__).resolve().parent.parent
for environment, branch in (("staging", "develop"), ("production", "master")):
    path = root / ".github" / "workflows" / f"deploy-{environment}.yml"
    content = path.read_text(encoding="utf-8")
    assert re.search(r"(?m)^  push:\s*\n    branches: \[" + branch + r"\]", content), (
        f"{environment}: missing {branch} push trigger"
    )
    header = re.search(r"(?m)^  deploy:\s*\n([\s\S]*?)(?=^    steps:)", content)
    assert header, f"{environment}: deployment job missing"
    guards = re.findall(r"(?m)^    if:\s*(.+)$", header.group(1))
    if environment == "production":
        assert guards == ["github.ref == 'refs/heads/master' && github.event_name != 'pull_request'"], (
            "production: deploy must run on master pushes/manual dispatch and never on PR"
        )
        assert "needs: build" in header.group(1) and "runs-on: dhole-production" in header.group(1)
        build = re.search(r"(?m)^  build:\s*\n([\s\S]*?)(?=^  deploy:)", content)
        assert build and "runs-on: ubuntu-latest" in build.group(1)
        assert "sha256sum -c SHA256SUMS" in content and "Acquire host deployment lease" in content
        assert "docker image prune" not in content
    else:
        assert not guards, f"{environment}: deployment job cannot be gated by a flag"
    assert not re.search(r"vars\.DHOLE_OPERATIONS_.*ENABLED", content), (
        f"{environment}: legacy flag gate found"
    )
print("PASS: Operations automatic branch deploy policy and guarded production artifact build")

staging = (root / ".github/workflows/deploy-staging.yml").read_text(encoding="utf-8")
hosted, local = staging.split("  deploy:\n", 1)
assert "runs-on: ubuntu-latest" in hosted and "uses: ./.github/actions/build-operations-images" in hosted
assert "actions/upload-artifact@v4" in hosted and "needs: build" in local
assert "actions/download-artifact@v4" in local and "sha256sum -c SHA256SUMS" in local
assert "docker load" in local and "--pull never" in local
assert "docker build" not in local and "docker pull" not in local
action = (root / ".github/actions/build-operations-images/action.yml").read_text(encoding="utf-8")
assert "github-token: ${{ secrets.GITHUB_TOKEN }}" in hosted
assert action.count("github_token=${{ inputs.github-token }}") == 2
assert action.count("load: true") == 2 and action.count("pull: true") == 3
assert "target: renderer" in action and "scope=operations-public-renderer-v1" in action
assert action.count("cache-to:") == 1 and "mode=min" in action
renderer = (root / "src/Dhole.Operations.Api/Dockerfile").read_text(encoding="utf-8").split(" AS renderer\n", 1)[1].split("FROM renderer AS final", 1)[0]
assert "libreoffice-writer" in renderer and "RENDERER_CACHE_EPOCH" in renderer
assert "COPY" not in renderer and "github_token" not in renderer
assert "uses: ./.github/actions/build-operations-images" in (root / ".github/workflows/deploy-production.yml").read_text(encoding="utf-8")
print("PASS: public renderer cache is isolated from private application layers and exact tags are retained")
print("PASS: Operations staging transfers verified hosted images without local registry builds")

production = (root / ".github/workflows/deploy-production.yml").read_text(encoding="utf-8")
for step in ("Ensure Operations PostgreSQL database (idempotent)", "Verify Operations SQL tables and migration history"):
    block = production.split(f"      - name: {step}\n", 1)[1].split("      - name:", 1)[0]
    assert "Deployment lease lost" in block, f"production: missing lease guard for {step}"
print("PASS: Operations production database and schema steps require the host lease")

# The API activates workflow stages, but the worker consumes their durable
# queue receipts. A missing worker binding silently leaves stages unassigned.
compose = (root / "deploy/docker-compose.operations.yml").read_text(encoding="utf-8")
api, worker = compose.split("  operations-workers:\n", 1)
binding = "      OperationsWorkflow2027__Enabled: ${OPERATIONS_WORKFLOW_2027_ENABLED:-false}"
assert api.count(binding) == 1, "Operations API workflow gate binding missing or duplicated"
assert worker.count(binding) == 1, "Operations worker workflow gate binding missing or duplicated"
assert "OPERATIONS_WORKFLOW_2027_ENABLED: 'true'" in staging, "Staging must exercise workflow recovery"
print("PASS: Operations API and worker use the same workflow feature flag")

# Panama handoff reconciliation requires both flags, not just Workflow2027.
itinerary_binding = "      OperationsItinerary__Enabled: ${OPERATIONS_ITINERARY_ENABLED:-false}"
assert api.count(itinerary_binding) == 1, "Operations API itinerary gate binding missing or duplicated"
assert worker.count(itinerary_binding) == 1, "Operations worker itinerary gate binding missing or duplicated"
assert "OPERATIONS_ITINERARY_ENABLED: 'true'" in staging, "Staging must exercise itinerary recovery"
print("PASS: Operations API and worker use the same itinerary feature flag")
