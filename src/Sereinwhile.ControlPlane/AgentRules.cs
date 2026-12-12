using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Input rules for the control plane. They are deliberately narrower than the
/// provider surface: a provider/model identifier is bounded opaque text and a
/// secret reference is an environment-style key name, never a credential value.
/// Every persisted model selector shares the same credential-shape guard.
/// </summary>
internal static class AgentRules
{
    public const int MaximumNameLength = 128;
    public const int MaximumGrants = 64;
    public const int MaximumBudgets = 8;

    /// <summary>
    /// Known credential prefixes. This is a narrow shape guard so an opaque
    /// selector cannot carry a bearer token, API key or JWT into persisted
    /// configuration; ordinary model identifiers remain free-form.
    /// </summary>
    private static readonly string[] CredentialPrefixes =
    [
        "sk-",
        "sk_",
        "rk-",
        "rk_",
        "pk-",
        "pk_",
        "ghp_",
        "gho_",
        "ghu_",
        "ghs_",
        "github_pat_",
        "xoxb-",
        "xoxp-",
        "xoxa-",
        "xoxr-",
        "xoxs-",
        "AKIA",
        "ASIA",
        "AIza",
        "ya29.",
    ];

    /// <summary>
    /// Detects a value whose leading shape matches a well-known credential family.
    /// It is intentionally prefix-based instead of entropy-based so common model
    /// identifiers such as <c>gpt-4.1-mini</c> are not rejected.
    /// </summary>
    public static bool IsCredentialShaped(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (string prefix in CredentialPrefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return value.StartsWith("eyJ", StringComparison.Ordinal)
            && value.Count(character => character == '.') == 2;
    }

    public static bool IsIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return false;
            }

            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or ':' or '/' or '@'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumNameLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        return !value.Any(char.IsControl);
    }

    /// <summary>
    /// Lowercase provider key such as <c>openai</c> or <c>azure-openai</c>. This is
    /// a selector, not a live capability probe.
    /// </summary>
    public static bool IsProvider(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 64
            || !char.IsAsciiLetterLower(value[0])
            || IsCredentialShaped(value))
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '.' or '_' or '-');
    }

    /// <summary>
    /// Provider model identifier. The exact model capability is not inferred from
    /// the name; a later provider adapter must probe it.
    /// </summary>
    public static bool IsModel(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128 || IsCredentialShaped(value))
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':' or '/' or '@');
    }

    /// <summary>
    /// Host-side secret key name, for example <c>SEREINWHILE_OPENAI_API_KEY</c>.
    /// Uppercase environment-style names cannot carry a typical bearer token or a
    /// free-form credential value into storage.
    /// </summary>
    public static bool IsSecretKeyName(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 128
            || !char.IsAsciiLetterUpper(value[0])
            || IsCredentialShaped(value))
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character == '_');
    }

    public static bool IsValidModel(AgentModelConfiguration? model) =>
        model is not null
        && IsProvider(model.Provider)
        && IsModel(model.Model)
        && IsSecretKeyName(model.SecretKeyName);

    public static bool IsValidCreate(CreateAgentCommand? command, DateTimeOffset now)
    {
        if (command is null
            || !IsIdentifier(command.OwnerUserId)
            || command.AgentId == Guid.Empty
            || !IsIdentifier(command.CommandId)
            || !IsName(command.Name)
            || !IsValidModel(command.Model)
            || command.Grants is null
            || command.Budgets is null
            || command.Grants.Count == 0
            || command.Grants.Count > MaximumGrants
            || command.Budgets.Count == 0
            || command.Budgets.Count > MaximumBudgets)
        {
            return false;
        }

        var grantIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (GrantDefinition grant in command.Grants)
        {
            if (grant is null
                || !IsIdentifier(grant.GrantId)
                || !IsIdentifier(grant.Capability)
                || !IsIdentifier(grant.Operation)
                || !IsIdentifier(grant.Purpose)
                || grant.Scope is null
                || !Enum.IsDefined(grant.ApprovalMode)
                || grant.Revoked
                || grant.ExpiresAt <= now
                || !grantIds.Add(grant.GrantId))
            {
                return false;
            }
        }

        var categories = new HashSet<BudgetCategory>();
        foreach (BudgetAllocationDefinition budget in command.Budgets)
        {
            if (budget is null
                || !Enum.IsDefined(budget.Category)
                || budget.LimitUnits < 0
                || !categories.Add(budget.Category))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidConfigureModel(ConfigureAgentModelCommand? command) =>
        command is not null
        && IsIdentifier(command.OwnerUserId)
        && command.AgentId != Guid.Empty
        && IsIdentifier(command.CommandId)
        && command.ExpectedVersion >= 1
        && IsValidModel(command.Model);

    public static bool IsValidStatusChange(ChangeAgentStatusCommand? command) =>
        command is not null
        && IsIdentifier(command.OwnerUserId)
        && command.AgentId != Guid.Empty
        && IsIdentifier(command.CommandId)
        && command.ExpectedVersion >= 1
        && Enum.IsDefined(command.Operation);

    public static bool IsValidEligibilityCheck(CheckModelWorkEligibilityCommand? command)
    {
        if (command is null
            || !IsIdentifier(command.OwnerUserId)
            || command.AgentId == Guid.Empty
            || command.Request is null)
        {
            return false;
        }

        AuthorizationRequest request = command.Request;
        return IsIdentifier(request.RequestId)
            && IsIdentifier(request.OwnerUserId)
            && IsIdentifier(request.AgentId)
            && string.Equals(request.OwnerUserId, command.OwnerUserId, StringComparison.Ordinal)
            && string.Equals(
                request.AgentId,
                command.AgentId.ToString("D"),
                StringComparison.Ordinal)
            && request.PolicyVersion > 0
            && request.Scope is not null
            && Enum.IsDefined(request.ApprovalMode)
            && Enum.IsDefined(request.BudgetCategory);
    }
}
