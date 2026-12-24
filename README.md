# Lost Teddy Release Passport — free alpha

**A green CI run is not proof of a working release.** Release Passport checks whether independently collected deployment, database and feature readback evidence matches an exact, predeclared release contract. A C#/.NET 10 CLI and composite GitHub Action, licensed under MIT; no third-party NuGet packages, application network requests, production writes, deployment commands or migrations. Source includes only the offline evidence validator, fixtures, and tests. It does not include any hosted monitoring, commercial features, or automated deployment collectors.

## Need help diagnosing a deployment or integration?

If CI says a release is green but the actual application behaves differently, Lost Teddy Productions offers a one-hour technical review of a scoped workflow. [Request an Integration Diagnostic (from $180)](https://contra.com/s/2NgeeLgZ-integration-diagnostic-one-hour-technical-review). The review is separate from this free MIT alpha; it is not a guarantee of a repair.

Please share only a nonconfidential description initially, never production secrets or customer records.

## Quick start

Install .NET 10 SDK and Python 3 (only for demo/test generation).

```sh
dotnet restore src/ReleasePassport --configfile NuGet.Config
dotnet build src/ReleasePassport -c Release --no-restore
python3 scripts/generate_demo.py demo
dotnet run --project src/ReleasePassport -c Release --no-build -- verify \
  demo/contract.json demo/evidence.json --artifact demo/artifact.txt
python3 scripts/smoke.py
```

The demo is generated locally with synthetic data and fresh timestamps. A successful report:

```json
{
  "schemaVersion": 1,
  "verdict": "pass",
  "localArtifactHashChecked": true,
  "evidenceAuthenticityVerified": false,
  "findings": []
}
```

Exit 0: all requested checks match. Exit 2: any assertion, missing data, stale readback, malformed data, unexpected evidence, or file error. Exit 64: incorrect command usage. Reports use generic codes and probe indexes; raw response values, environment IDs, and credentials are not logged. Set no secrets in input evidence. Ensure your collector writes only explicitly projected fields needed for tests.

## Release contract

The contract is a trusted, predeclared JSON file (not generated from whatever production happens to report). It specifies:

- `version`: 1.
- `environment`: the exact environment label.
- `commit`: lowercase full Git commit SHA (40 or 64 hex digits).
- `artifactDigest`: immutable artifact `sha256:` plus 64 lowercase hex digits.
- `buildVersion`: exact version identifier.
- `maxEvidenceAgeSeconds`: 1–86,400. Pick a short TTL relative to deployment.
- `migrations`: complete expected set of migration IDs and verified SHA-256 file digests (maximum 100 items). An empty set is valid only if no migrations are expected in scope; unexpected rows fail. Historical applied migrations count, not just migrations from the latest release. If an application has many migrations, this alpha's bound needs a future release.
- `probes`: 1–100 exact expected feature probe definitions (`id`, path, status, one or more JSON-pointer equality assertions). Pointers follow escaped RFC 6901 syntax; the empty pointer asserts the entire JSON value. A status-only health check is rejected. Use a feature-specific assertion plus deployed version identity when the endpoint exposes it.

## Readback evidence

Submit three independent readbacks using the same deployed environment and immutable deployment identifier. Each readback includes a UTC RFC 3339 timestamp observed on/after deployment and within the contract TTL:

- `deployment`: environment, deploymentId, commit, artifactDigest, buildVersion, deployedAt, and observedAt. Read these from a trusted deployment platform or signed build metadata returned by the actual running artifact. A pipeline's requested SHA is **not** a production observation.
- `database`: environment, deploymentId, observedAt, migrations. Collect the exact applied migration IDs/checksums using an independently read, authorized, minimal-permission database or migration-ledger export. Do not use the source repository's migration list to impersonate DB observations. Correlate this database to the deployment environment.
- `probes`: id, environment, deploymentId, observedAt, path (path only, not credentials/URL), HTTP status, and projected JSON response body. Your own approved probe runner collects output from the deployed feature (not from local mocks); the caller must independently validate actual target identity and prevent stale/cached responses. Probe credentials and sensitive content must never appear in evidence. Run destructive business operation tests only in a disposable test environment.

Use `--artifact <file>` when you can access the built artifact locally to separately hash it (up to 1 GiB). Without it, the CLI compares the independently supplied observed digest with the contract; it does not hash bytes by itself. This checks one regular artifact file, not an OCI manifest or entire deployment filesystem.

The alpha rejects unknown top-level/object fields, duplicate JSON names, duplicate migration/probe IDs, missing or extra migrations/probes, conflicting response values, an observation earlier than deployment, observations older than TTL, or future timestamps outside 30 seconds of clock skew. JSON files ≤ 1 MiB each; parser depth ≤ 32; IDs are short ASCII identifiers. All path strings are labels and are never fetched.

## GitHub Action

Use a reviewed local checkout. The calling repository and action code need a .NET 10 SDK on Linux with Bash and GNU coreutils; the action runs only on provided files and fails nonzero for mismatched release evidence.

```yaml
permissions:
  contents: read
jobs:
  verify-release:
    runs-on: ubuntu-24.04
    timeout-minutes: 5
    steps:
      - uses: actions/checkout@d23441a48e516b6c34aea4fa41551a30e30af803 # v6
        with:
          persist-credentials: false
      - uses: actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73 # v6
        with:
          dotnet-version: '10.0.405'
      # Your separately configured, trusted test/readback collector prepares evidence/evidence.json.
      - uses: ./path-to-reviewed-action
        with:
          contract: evidence/contract.json
          evidence: evidence/evidence.json
          artifact: evidence/artifact.tar
```

Pin reviewed action and workflow dependencies to full immutable commit SHAs; protect contract and evidence generation with branch protection and code review; authenticate collectors separately using least privilege. The composite only accepts paths within the caller's checked-out filesystem.

## What this proves — and does not

This validates consistency and freshness of evidence against expectations: commit/digest/build, complete migration inventory, correlated environment/deployment ID, and exact JSON feature assertions, with optional independent local file hashing. It **does not authenticate evidence or automatically interrogate production**. An attacker or faulty collector can fabricate all fields and pass, a selector may hit a cached or wrong replica, and a passing probe is not a full functional regression suite. A release contract generated from the observed evidence is meaningless. Database checksum support depends on the chosen migration ledger; unsupported providers need a separate verified collector. Stronger production use requires signed/protected evidence, trusted read-only collectors, deployment/DB identity attestation, multiple-replica checks as appropriate, and replay controls. A passed report is not permission to deploy and does not guarantee a rollout. No customer data or production connections were used in local alpha verification.

## License and support

MIT, Copyright (c) 2026 Lost Teddy Productions. This free offline alpha is experimental; it is not a production attestation or deployment tool. The local smoke tests and composite shell entry point are documented in QA.md. Hosted CI runs in Ubuntu with the pinned official checkout/setup-dotnet actions and the tested .NET SDK version. CI may fetch those actions and the SDK; the validator itself does not make network requests, and its NuGet config contains no package feeds. Official action commit references: [checkout](https://github.com/actions/checkout/commit/d23441a48e516b6c34aea4fa41551a30e30af803), [setup-dotnet](https://github.com/actions/setup-dotnet/commit/0f4a354dd5547a28c70b7853dbd95d5b67886e73). Report bugs with reproductions using synthetic evidence only; never submit production records or secrets in an issue.
