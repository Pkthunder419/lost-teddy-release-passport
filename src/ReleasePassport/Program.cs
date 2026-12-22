using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LostTeddy.ReleasePassport;

internal sealed class EvidenceException(string code) : Exception(code);

internal static class Program
{
    private const int MaxFile = 1024 * 1024;
    private const long MaxArtifact = 1024L * 1024 * 1024;
    private const int MaxItems = 100;
    private static readonly Regex Id = new(@"\A[A-Za-z0-9_.:-]{1,128}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Commit = new(@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z", RegexOptions.CultureInvariant);
    private static readonly Regex Digest = new(@"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant);

    public static int Main(string[] args)
    {
        if (args.Length is not (3 or 5) || args[0] != "verify" ||
            (args.Length == 5 && args[3] != "--artifact"))
        {
            Console.Error.WriteLine("Usage: ReleasePassport verify <contract.json> <evidence.json> [--artifact <file>]");
            return 64;
        }
        try
        {
            using var contract = Read(args[1]);
            using var evidence = Read(args[2]);
            var findings = Verify(contract.RootElement, evidence.RootElement, DateTimeOffset.UtcNow,
                args.Length == 5 ? args[4] : null);
            Print(findings, args.Length == 5);
            return findings.Count == 0 ? 0 : 2;
        }
        catch (EvidenceException ex) { Print([ex.Message], false); return 2; }
        catch (JsonException) { Print(["invalid-json"], false); return 2; }
        catch (IOException) { Print(["file-io-error"], false); return 2; }
        catch (UnauthorizedAccessException) { Print(["file-access-error"], false); return 2; }
        catch (ArgumentException) { Print(["invalid-argument"], false); return 2; }
    }

    private static void Print(List<string> findings, bool hashRequested) =>
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            verdict = findings.Count == 0 ? "pass" : "fail",
            localArtifactHashChecked = hashRequested && findings.Count == 0,
            evidenceAuthenticityVerified = false,
            findings = findings.ToArray()
        }, new JsonSerializerOptions { WriteIndented = true }));

    private static JsonDocument Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxFile) throw new EvidenceException("input-too-large");
        var bytes = new byte[MaxFile + 1];
        int length = 0, count;
        while (length < bytes.Length && (count = file.Read(bytes, length, bytes.Length - length)) > 0) length += count;
        if (length > MaxFile) throw new EvidenceException("input-too-large");
        var document = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 32 });
        try { RejectDuplicates(document.RootElement); return document; }
        catch { document.Dispose(); throw; }
    }

    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new EvidenceException("duplicate-json-property");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var child in value.EnumerateArray()) RejectDuplicates(child);
    }

    private static void Shape(JsonElement value, string code, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !new HashSet<string>(value.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal).SetEquals(keys))
            throw new EvidenceException(code);
    }

    private static string String(JsonElement value, string code, Regex? pattern = null)
    {
        if (value.ValueKind != JsonValueKind.String) throw new EvidenceException(code);
        var s = value.GetString()!;
        if (s.Length > 1024 || !((pattern ?? Id).IsMatch(s))) throw new EvidenceException(code);
        return s;
    }

    private static int Integer(JsonElement value, int min, int max, string code)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n < min || n > max)
            throw new EvidenceException(code);
        return n;
    }

    private static DateTimeOffset Time(JsonElement value, string code)
    {
        if (value.ValueKind != JsonValueKind.String) throw new EvidenceException(code);
        var s = value.GetString()!;
        if (!Regex.IsMatch(s, @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)\z", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ||
            t.Offset != TimeSpan.Zero) throw new EvidenceException(code);
        return t;
    }

    private static JsonElement[] Array(JsonElement value, string code)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxItems) throw new EvidenceException(code);
        return value.EnumerateArray().ToArray();
    }

    private static Dictionary<string, string> Migrations(JsonElement value, string code)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Array(value, code))
        {
            Shape(item, code, "id", "digest");
            if (!result.TryAdd(String(item.GetProperty("id"), code), String(item.GetProperty("digest"), code, Digest)))
                throw new EvidenceException(code + "-duplicate-id");
        }
        return result;
    }

    private static string PathValue(JsonElement value, string code)
    {
        if (value.ValueKind != JsonValueKind.String) throw new EvidenceException(code);
        var path = value.GetString()!;
        // Exact path label only, never interpreted as a URL or fetched.
        if (path.Length is < 1 or > 256 || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) ||
            path.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '?' or '#' or '\\'))
            throw new EvidenceException(code);
        return path;
    }

    private static string Pointer(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) throw new EvidenceException("invalid-assertion-pointer");
        var pointer = value.GetString()!;
        if (pointer.Length > 512 || (pointer.Length != 0 && pointer[0] != '/') ||
            pointer.Any(char.IsControl) || pointer.Count(c => c == '/') > 20)
            throw new EvidenceException("invalid-assertion-pointer");
        for (var i = 0; i < pointer.Length; i++)
            if (pointer[i] == '~' && (i + 1 >= pointer.Length || pointer[i + 1] is not ('0' or '1')))
                throw new EvidenceException("invalid-assertion-pointer");
        return pointer;
    }

    private static bool TryPointer(JsonElement root, string pointer, out JsonElement result)
    {
        result = root;
        if (pointer.Length == 0) return true;
        foreach (var raw in pointer[1..].Split('/'))
        {
            var segment = raw.Replace("~1", "/").Replace("~0", "~");
            if (result.ValueKind == JsonValueKind.Object)
            {
                if (!result.TryGetProperty(segment, out var next)) return false;
                result = next;
            }
            else if (result.ValueKind == JsonValueKind.Array && segment.Length > 0 &&
                (segment == "0" || segment[0] is >= '1' and <= '9') &&
                segment.All(c => c is >= '0' and <= '9') &&
                int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                index >= 0 && index < result.GetArrayLength())
                result = result[index];
            else return false;
        }
        return true;
    }

    private sealed record Probe(string Path, int Status, (string Pointer, JsonElement EqualsValue)[] Assertions);

    private static Dictionary<string, Probe> ProbeContract(JsonElement value)
    {
        var probes = new Dictionary<string, Probe>(StringComparer.Ordinal);
        foreach (var item in Array(value, "invalid-probe-contract"))
        {
            Shape(item, "invalid-probe-contract", "id", "path", "status", "assertions");
            var assertions = Array(item.GetProperty("assertions"), "invalid-probe-assertions");
            if (assertions.Length == 0) throw new EvidenceException("missing-feature-assertions");
            var list = new List<(string, JsonElement)>();
            foreach (var assertion in assertions)
            {
                Shape(assertion, "invalid-probe-assertions", "pointer", "equals");
                list.Add((Pointer(assertion.GetProperty("pointer")), assertion.GetProperty("equals")));
            }
            if (list.Select(a => a.Item1).Distinct(StringComparer.Ordinal).Count() != list.Count)
                throw new EvidenceException("duplicate-assertion-pointer");
            var probe = new Probe(PathValue(item.GetProperty("path"), "invalid-probe-path"),
                Integer(item.GetProperty("status"), 100, 599, "invalid-probe-status"), list.ToArray());
            if (!probes.TryAdd(String(item.GetProperty("id"), "invalid-probe-id"), probe))
                throw new EvidenceException("duplicate-probe-id");
        }
        if (probes.Count == 0) throw new EvidenceException("missing-feature-probes");
        return probes;
    }

    private static List<string> Verify(JsonElement contract, JsonElement evidence, DateTimeOffset now, string? artifact)
    {
        var issues = new List<string>();
        Shape(contract, "invalid-contract-shape", "version", "environment", "commit", "artifactDigest", "buildVersion",
            "maxEvidenceAgeSeconds", "migrations", "probes");
        Shape(evidence, "invalid-evidence-shape", "version", "deployment", "database", "probes");
        Integer(contract.GetProperty("version"), 1, 1, "unsupported-contract-version");
        Integer(evidence.GetProperty("version"), 1, 1, "unsupported-evidence-version");
        var env = String(contract.GetProperty("environment"), "invalid-contract-environment");
        var commit = String(contract.GetProperty("commit"), "invalid-contract-commit", Commit);
        var digest = String(contract.GetProperty("artifactDigest"), "invalid-contract-digest", Digest);
        var buildVersion = String(contract.GetProperty("buildVersion"), "invalid-build-version");
        var age = Integer(contract.GetProperty("maxEvidenceAgeSeconds"), 1, 86400, "invalid-max-evidence-age");
        var requiredMigrations = Migrations(contract.GetProperty("migrations"), "invalid-contract-migrations");
        var requiredProbes = ProbeContract(contract.GetProperty("probes"));
        var deployment = evidence.GetProperty("deployment");
        Shape(deployment, "invalid-deployment-shape", "environment", "deploymentId", "commit", "artifactDigest", "buildVersion",
            "deployedAt", "observedAt");
        var deploymentId = String(deployment.GetProperty("deploymentId"), "invalid-deployment-id");
        if (String(deployment.GetProperty("environment"), "invalid-deployment-environment") != env) issues.Add("deployment-environment-mismatch");
        if (String(deployment.GetProperty("commit"), "invalid-deployment-commit", Commit) != commit) issues.Add("deployment-commit-mismatch");
        if (String(deployment.GetProperty("artifactDigest"), "invalid-deployment-digest", Digest) != digest) issues.Add("deployment-digest-mismatch");
        if (String(deployment.GetProperty("buildVersion"), "invalid-deployment-version") != buildVersion) issues.Add("deployment-build-version-mismatch");
        var deployedAt = Time(deployment.GetProperty("deployedAt"), "invalid-deployed-at");
        var deployedObserved = Time(deployment.GetProperty("observedAt"), "invalid-deployment-observed-at");

        void CheckTime(DateTimeOffset t, string prefix)
        {
            if (t > now.AddSeconds(30)) issues.Add(prefix + "-future-observation");
            if ((now - t).TotalSeconds > age) issues.Add(prefix + "-stale-observation");
            if (t < deployedAt) issues.Add(prefix + "-before-deployment");
        }
        CheckTime(deployedObserved, "deployment");
        if (deployedAt > now.AddSeconds(30)) issues.Add("deployment-in-future");

        var db = evidence.GetProperty("database");
        Shape(db, "invalid-database-shape", "environment", "deploymentId", "observedAt", "migrations");
        if (String(db.GetProperty("environment"), "invalid-database-environment") != env) issues.Add("database-environment-mismatch");
        if (String(db.GetProperty("deploymentId"), "invalid-database-deployment-id") != deploymentId) issues.Add("database-deployment-id-mismatch");
        CheckTime(Time(db.GetProperty("observedAt"), "invalid-database-observed-at"), "database");
        var observedMigrations = Migrations(db.GetProperty("migrations"), "invalid-observed-migrations");
        foreach (var (key, value) in requiredMigrations)
            if (!observedMigrations.TryGetValue(key, out var actual)) issues.Add("migration-missing");
            else if (actual != value) issues.Add("migration-digest-mismatch");
        foreach (var key in observedMigrations.Keys)
            if (!requiredMigrations.ContainsKey(key)) issues.Add("unexpected-migration");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var probeIndex = 0;
        foreach (var probe in Array(evidence.GetProperty("probes"), "invalid-observed-probes"))
        {
            var prefix = $"probe[{probeIndex++}]";
            Shape(probe, "invalid-observed-probe-shape", "id", "environment", "deploymentId", "observedAt", "path", "status", "body");
            var id = String(probe.GetProperty("id"), "invalid-observed-probe-id");
            if (!ids.Add(id)) throw new EvidenceException("duplicate-observed-probe-id");
            if (String(probe.GetProperty("environment"), "invalid-probe-environment") != env) issues.Add(prefix + "-environment-mismatch");
            if (String(probe.GetProperty("deploymentId"), "invalid-probe-deployment-id") != deploymentId) issues.Add(prefix + "-deployment-id-mismatch");
            CheckTime(Time(probe.GetProperty("observedAt"), "invalid-probe-observed-at"), prefix);
            var path = PathValue(probe.GetProperty("path"), "invalid-observed-probe-path");
            var status = Integer(probe.GetProperty("status"), 100, 599, "invalid-observed-probe-status");
            if (!requiredProbes.TryGetValue(id, out var expected)) { issues.Add(prefix + "-unexpected"); continue; }
            if (path != expected.Path) issues.Add(prefix + "-path-mismatch");
            if (status != expected.Status) issues.Add(prefix + "-status-mismatch");
            var body = probe.GetProperty("body");
            for (var j = 0; j < expected.Assertions.Length; j++)
            {
                var assertion = expected.Assertions[j];
                if (!TryPointer(body, assertion.Pointer, out var actual) ||
                    !JsonElement.DeepEquals(actual, assertion.EqualsValue))
                    issues.Add(prefix + $"-assertion[{j}]-failed");
            }
        }
        foreach (var id in requiredProbes.Keys) if (!ids.Contains(id)) issues.Add("probe-missing");

        if (artifact is not null)
        {
            using var stream = new FileStream(artifact, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxArtifact) throw new EvidenceException("artifact-too-large");
            var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(stream));
            if (hash != digest) issues.Add("local-artifact-digest-mismatch");
        }

        return issues;
    }
}
