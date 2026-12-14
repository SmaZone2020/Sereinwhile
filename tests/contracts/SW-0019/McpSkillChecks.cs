using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sereinwhile.Tools;

namespace SW0019.TaskChecks;

internal static class McpSkillChecks
{
    private static readonly string[] AllowedTools =
    [
        "echo",
        "env",
        "fail",
        "isError",
        "oversized",
        "bad-result",
    ];

    public static async Task McpHandshakeAndCallsAsync()
    {
        McpResult<McpClient> connected = await McpClient.ConnectAsync(Options("happy")).ConfigureAwait(false);
        Check.Equal(McpError.None, connected.Error, "The MCP client connects.");
        Check.True(connected.Value is not null, "A connected client is returned.");
        await using McpClient client = connected.Value!;

        McpResult<IReadOnlyList<McpTool>> listed = await client.ListToolsAsync().ConfigureAwait(false);
        Check.Equal(McpError.None, listed.Error, "The tool list is read.");
        Check.Equal(6, listed.Value!.Count, "Both tool pages are read.");
        Check.Equal("echo", listed.Value[0].Name, "The tool order is preserved.");
        Check.Equal("bad-result", listed.Value[^1].Name, "The second page is read.");

        McpResult<McpCallOutcome> echo = await client.CallToolAsync(
            "echo",
            Json("""{"text":"hello"}""")).ConfigureAwait(false);
        Check.Equal(McpError.None, echo.Error, "The echo tool call succeeds.");
        Check.Equal("text", echo.Value!.Content[0].Type, "The text content type is preserved.");
        Check.Equal("hello", echo.Value.Content[0].Text, "The tool text is returned.");

        McpResult<McpCallOutcome> isError = await client.CallToolAsync(
            "isError",
            Json("{}")).ConfigureAwait(false);
        Check.Equal(McpError.None, isError.Error, "A tool-reported error is a protocol success.");
        Check.True(isError.Value!.IsError, "The tool error flag is preserved.");

        McpResult<McpCallOutcome> fail = await client.CallToolAsync(
            "fail",
            Json("{}")).ConfigureAwait(false);
        Check.Equal(McpError.ServerError, fail.Error, "A JSON-RPC error is typed.");
        Check.True(fail.Detail!.Contains("-32000", StringComparison.Ordinal), "The server error code is reported.");

        McpResult<McpCallOutcome> unlisted = await client.CallToolAsync(
            "not-reviewed",
            Json("{}")).ConfigureAwait(false);
        Check.Equal(McpError.ToolNotListed, unlisted.Error, "A tool outside the reviewed list is denied.");

        McpResult<McpCallOutcome> badResult = await client.CallToolAsync(
            "bad-result",
            Json("{}")).ConfigureAwait(false);
        Check.Equal(McpError.Protocol, badResult.Error, "A malformed tool result is rejected.");
    }

    public static async Task McpBoundsAndIsolationAsync()
    {
        string? previous = Environment.GetEnvironmentVariable("MCP_PARENT_SECRET");
        try
        {
            Environment.SetEnvironmentVariable("MCP_PARENT_SECRET", "top-secret");

            McpResult<McpClient> connected = await McpClient.ConnectAsync(Options("happy")).ConfigureAwait(false);
            Check.Equal(McpError.None, connected.Error, "The environment-isolation client connects.");
            await using (McpClient client = connected.Value!)
            {
                McpResult<IReadOnlyList<McpTool>> listed = await client.ListToolsAsync().ConfigureAwait(false);
                Check.Equal(McpError.None, listed.Error, "The listed tools are available.");
                McpResult<McpCallOutcome> env = await client.CallToolAsync("env", Json("{}")).ConfigureAwait(false);
                Check.Equal(McpError.None, env.Error, "The environment probe succeeds.");
                string text = env.Value!.Content[0].Text ?? "";
                Check.True(text.Contains("allowed=yes", StringComparison.Ordinal), "Explicit environment values are passed.");
                Check.True(text.Contains("secret=<missing>", StringComparison.Ordinal), "The parent environment is not inherited.");
            }

            McpResult<McpClient> badProtocol = await McpClient.ConnectAsync(Options("bad-protocol")).ConfigureAwait(false);
            Check.Equal(McpError.Protocol, badProtocol.Error, "An unsupported protocol version is rejected.");

            McpResult<McpClient> malformed = await McpClient.ConnectAsync(Options("malformed")).ConfigureAwait(false);
            Check.Equal(McpError.Protocol, malformed.Error, "Malformed JSON is rejected.");

            McpResult<McpClient> crash = await McpClient.ConnectAsync(Options("crash")).ConfigureAwait(false);
            Check.Equal(McpError.ProcessFailed, crash.Error, "A process exit during initialize is reported.");

            McpResult<McpClient> invalid = await McpClient.ConnectAsync(
                new McpServerOptions("", [])).ConfigureAwait(false);
            Check.Equal(McpError.InvalidRequest, invalid.Error, "Invalid options are rejected before start.");

            McpResult<McpClient> small = await McpClient.ConnectAsync(Options("happy", maxMessageBytes: 8_192)).ConfigureAwait(false);
            Check.Equal(McpError.None, small.Error, "The bounded client connects.");
            await using (McpClient client = small.Value!)
            {
                McpResult<IReadOnlyList<McpTool>> listed = await client.ListToolsAsync().ConfigureAwait(false);
                Check.Equal(McpError.None, listed.Error, "The bounded tool list is available.");
                McpResult<McpCallOutcome> oversized = await client.CallToolAsync("oversized", Json("{}")).ConfigureAwait(false);
                Check.Equal(McpError.TooLarge, oversized.Error, "An oversized response is rejected.");
            }

            McpResult<McpClient> filtered = await McpClient.ConnectAsync(
                Options("happy", allowedTools: ["echo"])).ConfigureAwait(false);
            Check.Equal(McpError.None, filtered.Error, "The filtered client connects.");
            await using (McpClient client = filtered.Value!)
            {
                McpResult<IReadOnlyList<McpTool>> listed = await client.ListToolsAsync().ConfigureAwait(false);
                Check.Equal(1, listed.Value!.Count, "Tools outside the reviewed allowlist are hidden.");
                McpResult<McpCallOutcome> denied = await client.CallToolAsync("env", Json("{}")).ConfigureAwait(false);
                Check.Equal(McpError.ToolNotListed, denied.Error, "A hidden tool cannot be called.");
            }

            McpResult<McpClient> hanging = await McpClient.ConnectAsync(Options("hang")).ConfigureAwait(false);
            Check.Equal(McpError.None, hanging.Error, "The hanging server initializes.");
            await using (McpClient client = hanging.Value!)
            {
                McpResult<IReadOnlyList<McpTool>> timedOut = await client.ListToolsAsync().ConfigureAwait(false);
                Check.Equal(McpError.Timeout, timedOut.Error, "A request timeout is typed.");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCP_PARENT_SECRET", previous);
        }
    }

    public static void ReviewedSkillCatalog()
    {
        string root = Path.Combine(Path.GetTempPath(), "sw0019-skills-" + Guid.NewGuid().ToString("N"));
        string outside = root + "-outside";
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);

            string approvedPath = WriteSkill(root, "skill-a", "skill-a", "A reviewed skill", "# Body", withScript: true);
            string approvedHash = Hash(approvedPath);
            WriteSkill(root, "skill-b", "other-name", "A malformed name", "# Body", withScript: false);
            WriteSkill(root, "skill-c", "skill-c", "An oversized skill", new string('x', 300_000), withScript: false);
            WriteSkill(outside, "outside", "outside", "An outside skill", "# Body", withScript: false);

            var loader = new ReviewedSkillLoader(root);
            IReadOnlyList<SkillLoadResult> loaded = loader.LoadAll(
            [
                new SkillCatalogEntry("skill-a", "skill-a", approvedHash),
            ]);
            Check.Equal(1, loaded.Count, "Only the catalogued skill is loaded.");
            Check.Equal(SkillError.None, loaded[0].Error, "The reviewed hash is accepted.");
            Check.Equal("skill-a", loaded[0].Skill!.Name, "The skill name is preserved.");
            Check.True(loaded[0].Skill!.HasScripts, "A bundled script is flagged.");
            Check.True(loaded[0].Skill!.Body.Contains("Body", StringComparison.Ordinal), "The body is loaded.");

            File.AppendAllText(approvedPath, "\nchanged", new UTF8Encoding(false));
            IReadOnlyList<SkillLoadResult> changed = loader.LoadAll(
            [
                new SkillCatalogEntry("skill-a", "skill-a", approvedHash),
            ]);
            Check.Equal(SkillError.HashMismatch, changed[0].Error, "Changed content is rejected.");

            IReadOnlyList<SkillLoadResult> malformed = loader.LoadAll(
            [
                new SkillCatalogEntry("skill-b", "skill-b", Hash(Path.Combine(root, "skill-b", "SKILL.md"))),
            ]);
            Check.Equal(SkillError.InvalidManifest, malformed[0].Error, "A mismatched frontmatter name is rejected.");

            IReadOnlyList<SkillLoadResult> tooLarge = loader.LoadAll(
            [
                new SkillCatalogEntry("skill-c", "skill-c", new string('a', 64)),
            ]);
            Check.Equal(SkillError.TooLarge, tooLarge[0].Error, "An oversized skill is rejected before hashing.");

            IReadOnlyList<SkillLoadResult> escaped = loader.LoadAll(
            [
                new SkillCatalogEntry("outside", "../outside", Hash(Path.Combine(outside, "outside", "SKILL.md"))),
            ]);
            Check.Equal(SkillError.UnsafePath, escaped[0].Error, "A path outside the root is rejected.");

            IReadOnlyList<SkillLoadResult> duplicate = loader.LoadAll(
            [
                new SkillCatalogEntry("skill-a", "skill-a", approvedHash),
                new SkillCatalogEntry("skill-a", "skill-a", approvedHash),
            ]);
            Check.Equal(SkillError.Duplicate, duplicate[1].Error, "A duplicate catalog name is rejected.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    private static McpServerOptions Options(
        string mode,
        int maxMessageBytes = 1_048_576,
        TimeSpan? timeout = null,
        IReadOnlyList<string>? allowedTools = null)
    {
        string host = Environment.ProcessPath
            ?? throw new InvalidOperationException("The test process path is unavailable.");
        var arguments = new List<string>();
        if (string.Equals(
                Path.GetFileNameWithoutExtension(host),
                "dotnet",
                StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add(typeof(McpSkillChecks).Assembly.Location);
        }

        arguments.Add("--mock-mcp-server");
        if (!string.Equals(mode, "happy", StringComparison.Ordinal))
        {
            arguments.Add($"--mode={mode}");
        }

        return new McpServerOptions(
            host,
            allowedTools ?? AllowedTools,
            Arguments: arguments,
            EnvironmentVariables: new Dictionary<string, string> { ["MCP_ALLOWED"] = "yes" },
            MaxMessageBytes: maxMessageBytes,
            RequestTimeout: timeout ?? TimeSpan.FromMilliseconds(500));
    }

    private static JsonElement Json(string value)
    {
        using JsonDocument document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static string WriteSkill(
        string root,
        string directory,
        string name,
        string description,
        string body,
        bool withScript)
    {
        string path = Path.Combine(root, directory);
        Directory.CreateDirectory(path);
        string content = $"---\nname: {name}\ndescription: {description}\n---\n{body}\n";
        string file = Path.Combine(path, "SKILL.md");
        File.WriteAllText(file, content, new UTF8Encoding(false));
        if (withScript)
        {
            File.WriteAllText(Path.Combine(path, "run.ps1"), "Write-Output reviewed", new UTF8Encoding(false));
        }

        return file;
    }

    private static string Hash(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
