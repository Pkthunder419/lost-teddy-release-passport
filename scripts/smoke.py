"""Exercise the built CLI as a subprocess, using temporary synthetic evidence."""
import copy
import json
import os
import subprocess
import sys
import tempfile
from datetime import datetime, timedelta, timezone
from pathlib import Path

from generate_demo import fixture

DOTNET = os.environ.get("DOTNET_HOST", "dotnet")
DLL = Path(__file__).resolve().parents[1] / "src/ReleasePassport/bin/Release/net10.0/ReleasePassport.dll"
PASS = 0
FAIL = 2
COUNT = 0


def check(label, code, expected=None, change=None, cchange=None, artifact=False, raw_evidence=None):
    global COUNT
    contract, evidence, content = fixture()
    # Ensure expectation and observation are independent objects.
    contract, evidence = copy.deepcopy(contract), copy.deepcopy(evidence)
    if change:
        change(evidence)
    if cchange:
        cchange(contract)
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp)
        (path / "contract.json").write_text(json.dumps(contract))
        (path / "evidence.json").write_text(json.dumps(evidence) if raw_evidence is None else raw_evidence)
        (path / "artifact").write_bytes(content if artifact is not False else b"")
        if artifact == "bad":
            (path / "artifact").write_bytes(b"wrong artifact")
        args = [DOTNET, str(DLL), "verify", str(path / "contract.json"), str(path / "evidence.json")]
        if artifact:
            args += ["--artifact", str(path / "artifact")]
        result = subprocess.run(args, text=True, capture_output=True, timeout=15)
        out = json.loads(result.stdout)
        assert result.returncode == code, (label, result.returncode, result.stdout, result.stderr)
        assert out["verdict"] == ("pass" if code == 0 else "fail")
        assert out["evidenceAuthenticityVerified"] is False
        if expected:
            assert expected in out["findings"], (label, out)
        if code == 0:
            assert out["localArtifactHashChecked"] == bool(artifact)
        assert "demo-build-123" not in result.stdout
        COUNT += 1
        print(f"PASS {label}")


def set_at(path, value):
    def apply(obj):
        for part in path[:-1]:
            obj = obj[part]
        obj[path[-1]] = value
    return apply


def main():
    check("matching readback, migrations, feature assertions, and local hash", PASS, artifact=True)
    check("valid without optional local artifact", PASS)
    check("commit mismatch", FAIL, "deployment-commit-mismatch", set_at(["deployment", "commit"], "b" * 40))
    check("digest mismatch", FAIL, "deployment-digest-mismatch", set_at(["deployment", "artifactDigest"], "sha256:" + "0" * 64))
    check("version mismatch", FAIL, "deployment-build-version-mismatch", set_at(["deployment", "buildVersion"], "2.0.0"))
    check("wrong deployment environment", FAIL, "deployment-environment-mismatch", set_at(["deployment", "environment"], "other"))
    check("local artifact mismatch", FAIL, "local-artifact-digest-mismatch", artifact="bad")
    check("missing migration", FAIL, "migration-missing", set_at(["database", "migrations"], []))
    check("migration checksum mismatch", FAIL, "migration-digest-mismatch", set_at(["database", "migrations", 0, "digest"], "sha256:" + "0" * 64))
    check("extra applied migration", FAIL, "unexpected-migration", lambda e: e["database"]["migrations"].append({"id":"extra","digest":"sha256:"+"0"*64}))
    check("duplicate migration IDs", FAIL, "invalid-observed-migrations-duplicate-id", lambda e:e["database"]["migrations"].append(e["database"]["migrations"][0]))
    check("database different deployment", FAIL, "database-deployment-id-mismatch", set_at(["database","deploymentId"],"old"))
    check("database environment mismatch", FAIL, "database-environment-mismatch", set_at(["database","environment"],"old"))
    check("missing feature probe", FAIL, "probe-missing", set_at(["probes"],[]))
    check("unexpected probe", FAIL, "probe[0]-unexpected", set_at(["probes",0,"id"],"other"))
    check("wrong probe path", FAIL, "probe[0]-path-mismatch", set_at(["probes",0,"path"],"/health"))
    check("wrong probe status", FAIL, "probe[0]-status-mismatch", set_at(["probes",0,"status"],503))
    check("green HTTP but disabled feature", FAIL, "probe[0]-assertion[0]-failed", set_at(["probes",0,"body","features","recordEditor"],False))
    check("missing body assertion", FAIL, "probe[0]-assertion[0]-failed", lambda e:e["probes"][0]["body"]["features"].pop("recordEditor"))
    check("incorrect data type", FAIL, "probe[0]-assertion[1]-failed", set_at(["probes",0,"body","features","maxCount"],"5"))
    check("probe build mismatch", FAIL, "probe[0]-assertion[2]-failed", set_at(["probes",0,"body","build"],"b"*40))
    check("different deployment probe", FAIL, "probe[0]-deployment-id-mismatch", set_at(["probes",0,"deploymentId"],"old"))
    check("probe environment mismatch", FAIL, "probe[0]-environment-mismatch", set_at(["probes",0,"environment"],"other"))
    check("duplicate observed probe", FAIL, "duplicate-observed-probe-id", lambda e:e["probes"].append(e["probes"][0]))
    old = (datetime.now(timezone.utc) - timedelta(minutes=10)).isoformat()
    future = (datetime.now(timezone.utc) + timedelta(minutes=10)).isoformat()
    check("stale deployment readback", FAIL, "deployment-stale-observation", set_at(["deployment","observedAt"],old))
    check("stale database readback", FAIL, "database-stale-observation", set_at(["database","observedAt"],old))
    check("pre-deploy probe", FAIL, "probe[0]-before-deployment", set_at(["probes",0,"observedAt"],old))
    check("future-dated probe", FAIL, "probe[0]-future-observation", set_at(["probes",0,"observedAt"],future))
    check("missing required top field", FAIL, "invalid-evidence-shape", lambda e:e.pop("database"))
    check("unknown evidence key", FAIL, "invalid-evidence-shape", lambda e:e.update({"unknown":1}))
    check("duplicate JSON keys", FAIL, "duplicate-json-property", raw_evidence='{"version":1,"version":1}')
    check("malformed JSON", FAIL, "invalid-json", raw_evidence="{")
    check("no feature checks allowed", FAIL, "missing-feature-probes", cchange=set_at(["probes"],[]))
    check("status-only probe rejected", FAIL, "missing-feature-assertions", cchange=set_at(["probes",0,"assertions"],[]))
    check("invalid pointer escape", FAIL, "invalid-assertion-pointer", cchange=set_at(["probes",0,"assertions",0,"pointer"],"/x~9"))
    check("unsupported contract version", FAIL, "unsupported-contract-version", cchange=set_at(["version"],2))
    check("ambiguous timestamps", FAIL, "invalid-deployment-observed-at", set_at(["deployment","observedAt"],"2026-01-01T00:00:00"))
    check("invalid commit with newline", FAIL, "invalid-deployment-commit", set_at(["deployment","commit"],"a"*40+"\n"))
    check("oversize input", FAIL, "input-too-large", raw_evidence=" "* (1024*1024+1))
    print(f"{COUNT} CLI scenarios passed")


if __name__ == "__main__":
    main()
