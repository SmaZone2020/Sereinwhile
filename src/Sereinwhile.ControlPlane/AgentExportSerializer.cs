using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Deterministic secret-free export serialization. The export contains the
/// host-side secret key name only; no credential value exists in the model.
/// </summary>
public static class AgentExportSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(AgentExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return JsonSerializer.Serialize(export, Options);
    }
}
