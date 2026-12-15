using System.Text.Json.Serialization;

namespace Sereinwhile.Host;

public sealed record ProviderReadinessDto(
    bool Configured,
    bool RouteValid,
    bool SecretAvailable,
    bool Ready,
    string? Provider,
    string? Model,
    string GuidanceKey,
    string Guidance);

public sealed record SetupStatusDto(
    bool SetupRequired,
    bool OwnerConfigured,
    bool ExistingWorkspace,
    bool ExistingAgents,
    string AuthMode,
    ProviderReadinessDto Provider);

public sealed record AuthSessionDto(
    bool Authenticated,
    string AuthMode,
    string? AuthMethod,
    bool OwnerConfigured,
    bool SetupRequired);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CompleteSetupRequest(string? SetupCode, string? Credential);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LoginRequest(string? Credential);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateFirstAgentRequest(string? Name = null, long? BudgetLimitUnits = null);

public sealed record FirstAgentDto(
    Guid AgentId,
    string Name,
    string Status,
    string Provider,
    string Model,
    long BudgetLimitUnits,
    IReadOnlyList<GrantDto> Grants);

public static class HostOnboardingDefaults
{
    public const long DefaultFirstAgentBudgetUnits = 100_000;
    public const int FirstAgentGrantLifetimeDays = 365;

    /// <summary>
    /// Stable grant expiry for idempotent management Agent creation. A wall-clock
    /// expiry would change the command fingerprint between retries.
    /// </summary>
    public static readonly DateTimeOffset ManagementGrantExpiry =
        new(2030, 12, 31, 23, 59, 59, TimeSpan.Zero);
}
