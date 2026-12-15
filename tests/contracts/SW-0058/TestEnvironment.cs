using System.Collections;

namespace Sereinwhile.Contracts.SW0058;

internal sealed class EnvScope : IDisposable
{
    private const string Prefix = "SEREINWHILE_";
    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

    public EnvScope()
    {
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || !key.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            _previous[key] = entry.Value as string;
        }

        Clear();
    }

    public void Set(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void SetBase()
    {
        Set("SEREINWHILE_OWNER_USER_ID", "owner-sw0058-unit");
        Set(
            "SEREINWHILE_DATABASE",
            "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=1;Command Timeout=1");
    }

    public void Dispose()
    {
        Clear();
        foreach ((string name, string? value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static void Clear()
    {
        var current = new List<string>();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && key.StartsWith(Prefix, StringComparison.Ordinal))
            {
                current.Add(key);
            }
        }

        foreach (string key in current)
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }
}
