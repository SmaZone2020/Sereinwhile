using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Canonical, non-secret command fingerprint. It binds an idempotency key to the
/// exact command payload so a changed retry is a typed conflict. Only identifiers
/// and the host-side secret key name are included; no credential value exists in
/// a command.
/// </summary>
internal static class CommandFingerprint
{
    public const string CreateAgent = "create-agent";
    public const string ConfigureModel = "configure-model";
    public const string ChangeStatus = "change-status";

    public static string ForCreate(CreateAgentCommand command)
    {
        var builder = new StringBuilder();
        Append(builder, CreateAgent);
        Append(builder, command.Name);
        Append(builder, command.Model.Provider);
        Append(builder, command.Model.Model);
        Append(builder, command.Model.SecretKeyName);
        foreach (GrantDefinition grant in command.Grants)
        {
            Append(builder, grant.GrantId);
            Append(builder, grant.Capability);
            Append(builder, grant.Operation);
            Append(builder, grant.Purpose);
            Append(builder, grant.Scope.Kind.ToString());
            Append(builder, grant.Scope.ScopeId);
            Append(builder, grant.Scope.Path);
            Append(builder, grant.ExpiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            Append(builder, grant.ApprovalMode.ToString());
            Append(builder, grant.Revoked ? "1" : "0");
        }

        foreach (BudgetAllocationDefinition budget in command.Budgets)
        {
            Append(builder, budget.Category.ToString());
            Append(builder, budget.LimitUnits.ToString(CultureInfo.InvariantCulture));
        }

        return Hash(builder);
    }

    public static string ForConfigureModel(ConfigureAgentModelCommand command)
    {
        var builder = new StringBuilder();
        Append(builder, ConfigureModel);
        Append(builder, command.ExpectedVersion.ToString(CultureInfo.InvariantCulture));
        Append(builder, command.Model.Provider);
        Append(builder, command.Model.Model);
        Append(builder, command.Model.SecretKeyName);
        return Hash(builder);
    }

    public static string ForChangeStatus(ChangeAgentStatusCommand command)
    {
        var builder = new StringBuilder();
        Append(builder, ChangeStatus);
        Append(builder, command.ExpectedVersion.ToString(CultureInfo.InvariantCulture));
        Append(builder, command.Operation.ToString());
        return Hash(builder);
    }

    private static void Append(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-1:");
        }
        else
        {
            builder.Append(value.Length.ToString(CultureInfo.InvariantCulture));
            builder.Append(':');
            builder.Append(value);
        }

        builder.Append(';');
    }

    private static string Hash(StringBuilder builder) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
}
