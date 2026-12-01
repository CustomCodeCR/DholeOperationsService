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
