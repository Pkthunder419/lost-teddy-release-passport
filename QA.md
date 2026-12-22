# Free alpha local verification

- Real .NET SDK 10.0.405: compiled Release target with zero warnings/errors.
- 39 CLI subprocess smoke cases passed: matching evidence with/without local artifact hash; SHA, digest, version, deployment and DB environment identity mismatches; missing/extra/wrong/duplicate migration IDs; missing/extra/duplicate feature probes; wrong status/path/body values, exact JSON types and escaped JSON pointers; wrong deployed build, stale/predeployment/future observations, malformed/duplicate/unsupported/oversized input; status-only and empty-probe contract rejection.
- Extracted the actual composite Action's shell body and ran it on a synthetic caller checkout. It passed, and rejected an evidence or artifact symlink escaping the checkout with exit 2 each.
- Demonstrated a feature returning HTTP 200 but reporting feature disabled: exit 2, finding "probe[0]-assertion[0]-failed".
- No remote API calls, live deployment, real production database, personal data, hosted Actions runner or public Marketplace upload used. No proof of authenticity; no provider collectors included.
