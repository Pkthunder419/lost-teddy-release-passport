"""Generate synthetic, fresh evidence files; no network or customer data."""
import argparse
import hashlib
import json
from datetime import datetime, timedelta, timezone
from pathlib import Path


def digest(data: bytes) -> str:
    return "sha256:" + hashlib.sha256(data).hexdigest()


def fixture():
    now = datetime.now(timezone.utc).replace(microsecond=0)
    deployed_at = (now - timedelta(seconds=20)).isoformat()
    observed_at = (now - timedelta(seconds=2)).isoformat()
    artifact = b"synthetic release artifact v1\n"
    commit = "a" * 40
    migrations = [{"id": "001_create_demo", "digest": digest(b"create table demo(id int);")}]
    deployment_id = "demo-build-123"
    common = {"environment": "staging-demo", "deploymentId": deployment_id, "observedAt": observed_at}
    contract = {
        "version": 1, "environment": "staging-demo", "commit": commit,
        "artifactDigest": digest(artifact), "buildVersion": "1.0.0", "maxEvidenceAgeSeconds": 300,
        "migrations": migrations,
        "probes": [
            {"id": "create-record", "path": "/demo/features", "status": 200,
             "assertions": [{"pointer": "/features/recordEditor", "equals": True},
                            {"pointer": "/features/maxCount", "equals": 5},
                            {"pointer": "/build", "equals": commit},
                            {"pointer": "/features/escaped~0~1", "equals": ["alpha", "beta"]},
                            {"pointer": "/features/escaped~0~1/0", "equals": "alpha"}]}
        ]
    }
    evidence = {
        "version": 1,
        "deployment": {**common, "commit": commit, "artifactDigest": digest(artifact),
                       "buildVersion": "1.0.0", "deployedAt": deployed_at},
        "database": {**common, "migrations": migrations},
        "probes": [{**common, "id": "create-record", "path": "/demo/features", "status": 200,
                    "body": {"build": commit, "features": {"recordEditor": True, "maxCount": 5,
                                                        "escaped~/": ["alpha", "beta"]}}}]
    }
    return contract, evidence, artifact


def main():
    cli = argparse.ArgumentParser()
    cli.add_argument("directory", type=Path)
    args = cli.parse_args()
    args.directory.mkdir(parents=True, exist_ok=True)
    contract, evidence, artifact = fixture()
    for name, value in (("contract.json", contract), ("evidence.json", evidence)):
        (args.directory / name).write_text(json.dumps(value, indent=2) + "\n")
    (args.directory / "artifact.txt").write_bytes(artifact)


if __name__ == "__main__":
    main()
