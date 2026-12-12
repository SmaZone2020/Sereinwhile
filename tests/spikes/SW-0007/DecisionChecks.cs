using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace PromptProbe;

// Host-side evidence for RFC-0017: operations.decision must reject semantic ID
// mismatches even when the JSON schema still accepts the payload, and a catalog
// rollback rehearsal proves the loader needs no translation files and restores
// the exact version/hash after tampering. Failures are reported, never swallowed.
internal static class DecisionChecks
{
    private const string DecisionModuleId = "operations.decision";
    private const string DecisionDirectory = "prompts/operations/decision";
    private const string TempPrefix = "sw0007-rollback-";
    private const string MarkerFileName = ".sw0007-rollback-probe";
    private const string MarkerContent = "SW-0007 isolated rollback rehearsal";

    // 13 manifests + 13 English runtimes + 9 schemas.
    private const int ExpectedCatalogFiles = 35;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static void Run(string root, IReadOnlyList<PromptModule>? modules, TestReporter r)
    {
        try
        {
            DecisionSemantics(root, modules, r);
        }
        catch (InvalidOperationException ex)
        {
            r.Fail("decision output semantics", ex.Message);
        }

        try
        {
            RollbackRehearsal(root, r);
        }
        catch (IOException ex)
        {
            r.Fail("rollback rehearsal", ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            r.Fail("rollback rehearsal", ex.Message);
        }
    }

    private static void DecisionSemantics(string root, IReadOnlyList<PromptModule>? modules, TestReporter r)
    {
        if (modules is null)
        {
            r.Fail("decision output semantics", "prompt modules were not loaded");
            return;
        }

        PromptModule? decision = FindModule(modules, DecisionModuleId);
        if (decision is null)
        {
            r.Fail("decision output semantics", "the decision module was not loaded");
            return;
        }

        string? schemaJson = decision.OutputSchemaJson;
        if (string.IsNullOrEmpty(schemaJson))
        {
            r.Fail("decision output semantics", "the decision module has no schema");
            return;
        }

        string schema = schemaJson;
        string fixturePath = Path.Combine(root, decision.Entry.RelativeDirectory, "tests", "valid.json");
        string fixture;
        try
        {
            fixture = File.ReadAllText(fixturePath);
        }
        catch (IOException ex)
        {
            r.Fail("decision output semantics", ex.Message);
            return;
        }
        catch (UnauthorizedAccessException ex)
        {
            r.Fail("decision output semantics", ex.Message);
            return;
        }

        try
        {
            DecisionOutput.Validate(schema, fixture);
            r.Pass("decision accepts the real valid fixture");
        }
        catch (InvalidDataException ex)
        {
            r.Fail("decision accepts the real valid fixture", ex.Message);
        }

        string unknownPreferred = ReplaceOnce(
            fixture,
            "\"preferred_id\": \"rest\"",
            "\"preferred_id\": \"propose\"");
        string[] forbiddenUnknown = { "propose", "No new evidence" };
        ExpectSemanticRejection(
            schema,
            unknownPreferred,
            forbiddenUnknown,
            r,
            "decision rejects a preferred id outside candidates");

        string caseMismatch = ReplaceOnce(
            fixture,
            "\"preferred_id\": \"rest\"",
            "\"preferred_id\": \"REST\"");
        string[] forbiddenCase = { "rest", "REST" };
        ExpectSemanticRejection(
            schema,
            caseMismatch,
            forbiddenCase,
            r,
            "decision rejects a preferred id differing only by case");

        string duplicate = DuplicateCandidate(fixture);
        string[] forbiddenDuplicate = { "private-marker", "rest" };
        ExpectSemanticRejection(
            schema,
            duplicate,
            forbiddenDuplicate,
            r,
            "decision rejects duplicate candidate ids");

        string emptyId = EmptyCandidateId(fixture);
        string[] forbiddenEmpty = { "No new evidence" };
        ExpectSemanticRejection(
            schema,
            emptyId,
            forbiddenEmpty,
            r,
            "decision rejects an empty candidate id");
    }

    private static void ExpectSemanticRejection(
        string schema,
        string output,
        string[] forbidden,
        TestReporter r,
        string name)
    {
        try
        {
            OutputSchema.Validate(schema, output);
        }
        catch (InvalidDataException ex)
        {
            r.Fail(name, "the synthetic mutation must still pass structural validation: " + ex.Message);
            return;
        }

        string message;
        try
        {
            DecisionOutput.Validate(schema, output);
            r.Fail(name, "expected a semantic rejection");
            return;
        }
        catch (InvalidDataException ex)
        {
            message = ex.Message;
        }

        foreach (string value in forbidden)
        {
            if (message.Contains(value, StringComparison.Ordinal))
            {
                r.Fail(name, "the rejection message exposed a private value");
                return;
            }
        }

        r.Pass(name);
    }

    private static string DuplicateCandidate(string fixture)
    {
        JsonObject root = JsonNode.Parse(fixture)?.AsObject()
            ?? throw new InvalidOperationException("The decision fixture must be a JSON object.");
        JsonArray candidates = root["candidates"]?.AsArray()
            ?? throw new InvalidOperationException("The decision fixture must contain candidates.");

        JsonObject duplicate = (JsonObject)candidates[0]!.DeepClone();
        duplicate["objective"] = "private-marker objective";
        candidates.Add(duplicate);
        return root.ToJsonString();
    }

    private static string EmptyCandidateId(string fixture)
    {
        JsonObject root = JsonNode.Parse(fixture)?.AsObject()
            ?? throw new InvalidOperationException("The decision fixture must be a JSON object.");
        JsonArray candidates = root["candidates"]?.AsArray()
            ?? throw new InvalidOperationException("The decision fixture must contain candidates.");

        candidates[0]!.AsObject()["id"] = string.Empty;
        root["preferred_id"] = string.Empty;
        return root.ToJsonString();
    }

    private static void RollbackRehearsal(string root, TestReporter r)
    {
        string tempRoot = Path.Combine(
            Path.GetFullPath(Path.GetTempPath()),
            TempPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            File.WriteAllBytes(Path.Combine(tempRoot, MarkerFileName), Utf8.GetBytes(MarkerContent));

            try
            {
                CopyTrustedCatalog(root, tempRoot);

                IReadOnlyDictionary<string, (string Version, string Sha256)> original = LoadOriginal(tempRoot, r);
                if (original.Count == 0)
                {
                    return;
                }

                RehearseTamperedRuntime(tempRoot, r);
                RehearseMissingSchema(tempRoot, r);
                RehearseUnsafeManifest(tempRoot, r);
                RehearseRestoredReload(tempRoot, original, r);
            }
            catch (InvalidDataException ex)
            {
                r.Fail("rollback rehearsal", ex.Message);
            }
            catch (IOException ex)
            {
                r.Fail("rollback rehearsal", ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                r.Fail("rollback rehearsal", ex.Message);
            }
        }
        finally
        {
            RemoveIsolatedCatalog(tempRoot, r);
        }
    }

    private static void CopyTrustedCatalog(string root, string tempRoot)
    {
        int copied = 0;
        foreach (CatalogEntry entry in TrustedCatalog.Entries)
        {
            CopyTrustedFile(root, tempRoot, entry.RelativeDirectory, TrustedCatalog.ManifestFileName);
            CopyTrustedFile(root, tempRoot, entry.RelativeDirectory, TrustedCatalog.RuntimeFileName);
            copied += 2;

            if (entry.Mode == OutputMode.Structured)
            {
                CopyTrustedFile(root, tempRoot, entry.RelativeDirectory, TrustedCatalog.SchemaFileName);
                copied++;
            }
        }

        if (copied != ExpectedCatalogFiles)
        {
            throw new InvalidDataException("The trusted catalog does not contain the expected 35 files.");
        }
    }

    private static void CopyTrustedFile(string root, string tempRoot, string relativeDirectory, string fileName)
    {
        string source = Path.Combine(root, relativeDirectory, fileName);
        if (!File.Exists(source))
        {
            throw new InvalidDataException($"Trusted prompt file is missing: '{fileName}'.");
        }

        string destination = Path.Combine(tempRoot, relativeDirectory, fileName);
        string? destinationDirectory = Path.GetDirectoryName(destination);
        if (destinationDirectory is null)
        {
            throw new InvalidDataException($"Cannot resolve a destination for '{fileName}'.");
        }

        Directory.CreateDirectory(destinationDirectory);
        File.WriteAllBytes(destination, File.ReadAllBytes(source));
    }

    private static IReadOnlyDictionary<string, (string Version, string Sha256)> LoadOriginal(string tempRoot, TestReporter r)
    {
        const string name = "rollback catalog loads 13 English texts and 9 schemas without translations";
        var signatures = new Dictionary<string, (string Version, string Sha256)>(StringComparer.Ordinal);

        try
        {
            var loader = new PromptFileLoader(tempRoot);
            IReadOnlyList<PromptModule> modules = loader.LoadAll();

            foreach (PromptModule module in modules)
            {
                signatures[module.Entry.Id] = (module.Manifest.Version, module.Manifest.Sha256);
            }

            bool loaded = modules.Count == TrustedCatalog.Entries.Count
                && signatures.Count == TrustedCatalog.Entries.Count
                && loader.ReadFiles.Count == ExpectedCatalogFiles
                && CountCatalogFiles(tempRoot) == ExpectedCatalogFiles
                && !HasTranslationFile(tempRoot)
                && !HasTranslationPath(loader.ReadFiles);

            if (loaded)
            {
                r.Pass(name);
            }
            else
            {
                signatures.Clear();
                r.Fail(name, "the isolated catalog did not load exactly the 13 English runtimes and 9 schemas");
            }
        }
        catch (InvalidDataException ex)
        {
            signatures.Clear();
            r.Fail(name, ex.Message);
        }

        return signatures;
    }

    private static void RehearseTamperedRuntime(string tempRoot, TestReporter r)
    {
        string path = Path.Combine(tempRoot, DecisionDirectory, TrustedCatalog.RuntimeFileName);
        byte[] original = File.ReadAllBytes(path);

        try
        {
            File.WriteAllBytes(path, AppendUtf8(original, "\n# tampered\n"));
            ExpectLoadRejected(tempRoot, r, "rollback rejects a tampered runtime text");
        }
        finally
        {
            File.WriteAllBytes(path, original);
        }
    }

    private static void RehearseMissingSchema(string tempRoot, TestReporter r)
    {
        string path = Path.Combine(tempRoot, DecisionDirectory, TrustedCatalog.SchemaFileName);
        byte[] original = File.ReadAllBytes(path);

        try
        {
            File.Delete(path);
            ExpectLoadRejected(tempRoot, r, "rollback rejects a missing schema file");
        }
        finally
        {
            File.WriteAllBytes(path, original);
        }
    }

    private static void RehearseUnsafeManifest(string tempRoot, TestReporter r)
    {
        string path = Path.Combine(tempRoot, DecisionDirectory, TrustedCatalog.ManifestFileName);
        byte[] original = File.ReadAllBytes(path);

        try
        {
            string text = StrictUtf8.GetString(original);
            string mutated = ReplaceOnce(text, "runtime: prompt.en.md", "runtime: ../prompt.en.md");
            File.WriteAllBytes(path, Utf8.GetBytes(mutated));
            ExpectLoadRejected(tempRoot, r, "rollback rejects an unsafe runtime manifest");
        }
        finally
        {
            File.WriteAllBytes(path, original);
        }
    }

    private static void RehearseRestoredReload(
        string tempRoot,
        IReadOnlyDictionary<string, (string Version, string Sha256)> original,
        TestReporter r)
    {
        const string name = "rollback restores the exact original version and hash";

        try
        {
            var loader = new PromptFileLoader(tempRoot);
            IReadOnlyList<PromptModule> modules = loader.LoadAll();

            bool restored = modules.Count == original.Count
                && loader.ReadFiles.Count == ExpectedCatalogFiles;

            foreach (PromptModule module in modules)
            {
                if (!original.TryGetValue(module.Entry.Id, out var signature) ||
                    !string.Equals(signature.Version, module.Manifest.Version, StringComparison.Ordinal) ||
                    !string.Equals(signature.Sha256, module.Manifest.Sha256, StringComparison.Ordinal))
                {
                    restored = false;
                }
            }

            if (restored)
            {
                r.Pass(name);
            }
            else
            {
                r.Fail(name, "the reloaded version or hash differs from the original");
            }
        }
        catch (InvalidDataException ex)
        {
            r.Fail(name, ex.Message);
        }
    }

    private static void ExpectLoadRejected(string tempRoot, TestReporter r, string name)
    {
        try
        {
            _ = new PromptFileLoader(tempRoot).LoadAll();
            r.Fail(name, "expected the load to fail");
        }
        catch (InvalidDataException)
        {
            r.Pass(name);
        }
    }

    private static void RemoveIsolatedCatalog(string tempRoot, TestReporter r)
    {
        const string name = "rollback removes only its verified temporary catalog";

        try
        {
            if (!IsVerifiedCatalog(tempRoot))
            {
                r.Fail(name, "refused to remove an unverified directory");
                return;
            }

            Directory.Delete(tempRoot, recursive: true);
            if (Directory.Exists(tempRoot))
            {
                r.Fail(name, "the temporary catalog still exists");
                return;
            }

            r.Pass(name);
        }
        catch (IOException ex)
        {
            r.Fail(name, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            r.Fail(name, ex.Message);
        }
    }

    private static bool IsVerifiedCatalog(string tempRoot)
    {
        string tempBase = Path.GetFullPath(Path.GetTempPath());
        string prefix = Path.EndsInDirectorySeparator(tempBase)
            ? tempBase
            : tempBase + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(tempRoot);

        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(full).StartsWith(TempPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string marker = Path.Combine(full, MarkerFileName);
        return File.Exists(marker)
            && string.Equals(File.ReadAllText(marker), MarkerContent, StringComparison.Ordinal);
    }

    private static int CountCatalogFiles(string tempRoot)
    {
        int count = 0;
        foreach (string file in Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories))
        {
            if (!string.Equals(Path.GetFileName(file), MarkerFileName, StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    private static bool HasTranslationFile(string tempRoot)
    {
        foreach (string file in Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".zh-CN.md", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTranslationPath(IReadOnlyList<string> files)
    {
        foreach (string file in files)
        {
            if (file.Contains("zh-CN", StringComparison.Ordinal) ||
                file.Contains("prompt.zh", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static PromptModule? FindModule(IReadOnlyList<PromptModule> modules, string id)
    {
        foreach (PromptModule module in modules)
        {
            if (string.Equals(module.Entry.Id, id, StringComparison.Ordinal))
            {
                return module;
            }
        }

        return null;
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new InvalidOperationException("The expected fixture anchor was not found.");
        }

        return text.Substring(0, index) + newValue + text.Substring(index + oldValue.Length);
    }

    private static byte[] AppendUtf8(byte[] original, string text)
    {
        byte[] suffix = Utf8.GetBytes(text);
        var combined = new byte[original.Length + suffix.Length];
        Buffer.BlockCopy(original, 0, combined, 0, original.Length);
        Buffer.BlockCopy(suffix, 0, combined, original.Length, suffix.Length);
        return combined;
    }
}
