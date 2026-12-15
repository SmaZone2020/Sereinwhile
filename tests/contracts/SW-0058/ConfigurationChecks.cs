using Sereinwhile.Host;
using Sereinwhile.Tools;

namespace Sereinwhile.Contracts.SW0058;

internal static class ConfigurationChecks
{
    public static Task RunAsync()
    {
        ReasoningAndImageConfiguration();
        RadarConfiguration();
        SkillsConfiguration();
        McpRegistryChecks();
        return Task.CompletedTask;
    }

    private static void ReasoningAndImageConfiguration()
    {
        using (var env = new EnvScope())
        {
            env.SetBase();
            HostConfiguration configuration = HostConfiguration.Load();
            Check.True(configuration.ReasoningEffort is null, "reasoning effort defaults to unset");
            Check.False(configuration.ImageInputEnabled, "image input defaults to disabled");
            Check.True(configuration.RadarFeeds.Count == 0, "Radar feeds default empty");
            Check.True(configuration.RadarIntervalSeconds is null, "Radar loop defaults disabled");
            Check.True(configuration.McpConfigFile is null, "MCP config defaults unset");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_REASONING_EFFORT", "MeDiUm");
            env.Set("SEREINWHILE_EFFORT_OPTIONS", "low, medium, high");
            env.Set("SEREINWHILE_IMAGE_INPUT", "1");
            HostConfiguration configuration = HostConfiguration.Load();
            Check.Equal("medium", configuration.ReasoningEffort ?? string.Empty, "reasoning effort normalized lowercase");
            Check.True(configuration.ImageInputEnabled, "image input enabled by 1");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_IMAGE_INPUT", "true");
            Check.True(HostConfiguration.Load().ImageInputEnabled, "image input enabled by true");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_IMAGE_INPUT", "0");
            Check.False(HostConfiguration.Load().ImageInputEnabled, "image input disabled by 0");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_REASONING_EFFORT", "extreme");
            InvalidOperationException invalidEffort = Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "unsupported reasoning effort rejected");
            Check.Contains("SEREINWHILE_REASONING_EFFORT", invalidEffort.Message, "error names reasoning variable");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_REASONING_EFFORT", "high");
            env.Set("SEREINWHILE_EFFORT_OPTIONS", "low,max");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "effort options must include selected effort");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_EFFORT_OPTIONS", "low,ultra");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "unsupported effort option rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_IMAGE_INPUT", "yes");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "non-boolean image flag rejected");
        }
    }

    private static void RadarConfiguration()
    {
        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_INTERVAL_SECONDS", "1");
            HostConfiguration configuration = HostConfiguration.Load();
            Check.Equal(1, configuration.RadarFeeds.Count, "Radar feed parsed");
            Check.Equal(1, configuration.RadarIntervalSeconds ?? -1, "Radar interval parsed");
            Check.Equal(1, configuration.RadarAllowedHostSuffixes.Count, "Radar allowed host derives from feed");
            Check.Equal("feeds.example.org", configuration.RadarAllowedHostSuffixes[0], "derived host suffix");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_ALLOWED_HOSTS", "example.org");
            Check.Equal(1, HostConfiguration.Load().RadarAllowedHostSuffixes.Count, "explicit suffix allowed");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "http://feeds.example.org/rss.xml");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "HTTP Radar feed rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://user:pass@feeds.example.org/rss.xml");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "credentialed Radar feed rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set(
                "SEREINWHILE_RADAR_FEEDS",
                "https://feeds.example.org/rss.xml,https://FEEDS.example.org/rss.xml");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "duplicate Radar feed rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_ALLOWED_HOSTS", "example.com");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "allowed hosts must cover configured feeds");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_ALLOWED_HOSTS", "example.org/path");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "invalid allowed host suffix rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_INTERVAL_SECONDS", "1");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "Radar interval without feeds rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_INTERVAL_SECONDS", "0");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "Radar interval below range rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set("SEREINWHILE_RADAR_FEEDS", "https://feeds.example.org/rss.xml");
            env.Set("SEREINWHILE_RADAR_INTERVAL_SECONDS", "3601");
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "Radar interval above range rejected");
        }

        using (var env = new EnvScope())
        {
            env.SetBase();
            env.Set(
                "SEREINWHILE_RADAR_FEEDS",
                string.Join(',', Enumerable.Range(0, 9).Select(index => $"https://feeds{index}.example.org/rss.xml")));
            Check.Throws<InvalidOperationException>(
                () => HostConfiguration.Load(),
                "too many Radar feeds rejected");
        }
    }

    private static void SkillsConfiguration()
    {
        using var env = new EnvScope();
        env.SetBase();
        env.Set("SEREINWHILE_SKILLS_ROOT", Path.Combine(Path.GetTempPath(), "sw0058-skills"));
        Check.Throws<InvalidOperationException>(
            () => HostConfiguration.Load(),
            "skills root requires catalog file");
    }

    private static void McpRegistryChecks()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("sw0058-unit-");
        try
        {
            string valid = Path.Combine(directory.FullName, "mcp-valid.json");
            File.WriteAllText(valid, """
                {
                  "servers": [
                    {
                      "id": "mock",
                      "command": "node",
                      "allowedTools": ["echo", "fail"],
                      "arguments": ["mock-mcp.mjs"],
                      "environmentVariables": { "SYNTHETIC_FLAG": "1" },
                      "requestTimeoutSeconds": 5
                    }
                  ]
                }
                """);
            HostConfiguration configuration = LoadWithMcp(valid);
            var registry = new HostMcpRegistry(configuration);
            IReadOnlyList<HostMcpToolDescriptor> tools = registry.ListTools();
            Check.Equal(2, tools.Count, "MCP allowlist loaded");
            Check.Equal("mock:echo", tools[0].ToolName, "first effective tool name sorted");
            Check.Equal("mock:fail", tools[1].ToolName, "second effective tool name sorted");
            Check.True(registry.Contains("mock:echo"), "configured tool is resolvable");
            Check.False(registry.Contains("mock:missing"), "unknown tool is not resolvable");
            Check.False(registry.Contains(null), "null tool is not resolvable");
            Check.True(
                registry.TryResolve("mock:echo", out string rawName, out McpServerOptions options)
                && rawName == "echo"
                && options.Command == "node",
                "tool resolution exposes raw name and server options");

            string missing = Path.Combine(directory.FullName, "missing.json");
            Check.Throws<InvalidOperationException>(
                () => new HostMcpRegistry(LoadWithMcp(missing)),
                "missing MCP config fails closed");

            CheckInvalidMcp(directory, "invalid-json.json", "{not-json", "malformed MCP JSON");
            CheckInvalidMcp(directory, "unknown-field.json", """
                { "servers": [ { "id": "mock", "command": "node", "allowedTools": ["echo"], "extra": true } ] }
                """, "unknown MCP config field");
            CheckInvalidMcp(directory, "duplicate-server.json", """
                {
                  "servers": [
                    { "id": "mock", "command": "node", "allowedTools": ["echo"] },
                    { "id": "mock", "command": "node", "allowedTools": ["fail"] }
                  ]
                }
                """, "duplicate MCP server id");
            CheckInvalidMcp(directory, "duplicate-tool.json", """
                { "servers": [ { "id": "mock", "command": "node", "allowedTools": ["echo", "echo"] } ] }
                """, "duplicate MCP tool name");
            CheckInvalidMcp(directory, "bad-server-id.json", """
                { "servers": [ { "id": "Mock", "command": "node", "allowedTools": ["echo"] } ] }
                """, "invalid MCP server id");
            CheckInvalidMcp(directory, "bad-tool-name.json", """
                { "servers": [ { "id": "mock", "command": "node", "allowedTools": ["bad name"] } ] }
                """, "invalid MCP tool name");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckInvalidMcp(DirectoryInfo directory, string fileName, string json, string label)
    {
        string path = Path.Combine(directory.FullName, fileName);
        File.WriteAllText(path, json);
        Check.Throws<InvalidOperationException>(
            () => new HostMcpRegistry(LoadWithMcp(path)),
            label);
    }

    private static HostConfiguration LoadWithMcp(string path)
    {
        using var env = new EnvScope();
        env.SetBase();
        env.Set("SEREINWHILE_MCP_CONFIG_FILE", path);
        return HostConfiguration.Load();
    }
}
