using System.Data.Common;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

internal static class HostAuthEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService,
        AuthFailureLimiter loginLimiter)
    {
        app.MapGet(
            "/api/setup/status",
            async (
                AgentControlService control,
                IProviderSecretResolver secrets,
                CancellationToken cancellationToken) =>
            {
                bool ownerConfigured;
                try
                {
                    ownerConfigured = await authService
                        .IsOwnerConfiguredAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (DbException)
                {
                    return StoreUnavailable("The owner auth store is unavailable.");
                }

                AgentListResult agents = await control
                    .ListAgentsAsync(configuration.OwnerUserId, cancellationToken)
                    .ConfigureAwait(false);
                if (!agents.Succeeded)
                {
                    return StoreUnavailable("The Agent store is unavailable.");
                }

                bool existing = agents.Agents.Count > 0;
                ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(configuration, secrets);
                return Results.Ok(new SetupStatusDto(
                    SetupRequired: !configuration.DevNoAuth && !ownerConfigured,
                    OwnerConfigured: ownerConfigured,
                    ExistingWorkspace: existing,
                    ExistingAgents: existing,
                    AuthMode: configuration.DevNoAuth ? "dev-no-auth" : "owner",
                    Provider: ToDto(readiness)));
            });

        app.MapPost(
            "/api/setup/complete",
            async (
                HttpContext context,
                CompleteSetupRequest request,
                CancellationToken cancellationToken) =>
            {
                if (authService.DevNoAuth)
                {
                    return Error(OwnerAuthError.SetupDisabled);
                }

                if (request is null
                    || string.IsNullOrWhiteSpace(request.SetupCode)
                    || !OwnerCredentialRules.IsValid(request.Credential))
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "A setup code and a valid owner credential (12-256 characters) are required."));
                }

                OwnerSetupCompletion result = await authService
                    .CompleteSetupAsync(request.SetupCode, request.Credential, cancellationToken)
                    .ConfigureAwait(false);
                if (result.Error != OwnerAuthError.None || result.SessionToken is null)
                {
                    return Error(result.Error);
                }

                authService.SetSessionCookie(
                    context.Response,
                    result.SessionToken,
                    result.ExpiresAt,
                    configuration.UsesHttps);
                return Results.Ok(new AuthSessionDto(true, "owner", "session", true, false));
            });

        app.MapPost(
            "/api/auth/login",
            async (
                HttpContext context,
                LoginRequest request,
                CancellationToken cancellationToken) =>
            {
                if (authService.DevNoAuth)
                {
                    return Error(OwnerAuthError.AuthDisabled);
                }

                string address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                if (loginLimiter.IsBlocked(address))
                {
                    return TooManyRequests();
                }

                if (request is null || !OwnerCredentialRules.IsValid(request.Credential))
                {
                    return loginLimiter.TryAcquire(address)
                        ? Results.BadRequest(new ApiError(
                            "InvalidRequest",
                            "A valid owner credential is required."))
                        : TooManyRequests();
                }

                OwnerLoginCompletion result = await authService
                    .LoginAsync(request.Credential, cancellationToken)
                    .ConfigureAwait(false);
                if (result.Error == OwnerAuthError.InvalidCredentials)
                {
                    return loginLimiter.TryAcquire(address)
                        ? Results.Json(
                            new ApiError("InvalidCredentials", "The owner credential is incorrect."),
                            statusCode: StatusCodes.Status401Unauthorized)
                        : TooManyRequests();
                }

                if (result.Error != OwnerAuthError.None || result.SessionToken is null)
                {
                    return Error(result.Error);
                }

                authService.SetSessionCookie(
                    context.Response,
                    result.SessionToken,
                    result.ExpiresAt,
                    configuration.UsesHttps);
                return Results.Ok(new AuthSessionDto(true, "owner", "session", true, false));
            });

        app.MapPost(
            "/api/auth/logout",
            async (HttpContext context, CancellationToken cancellationToken) =>
            {
                if (authService.DevNoAuth)
                {
                    authService.ClearSessionCookie(context.Response, configuration.UsesHttps);
                    return Results.NoContent();
                }

                string? token = authService.ReadSessionCookie(context.Request);
                try
                {
                    await authService.LogoutAsync(token, cancellationToken).ConfigureAwait(false);
                }
                catch (DbException)
                {
                    return StoreUnavailable("The owner session store is unavailable.");
                }

                authService.ClearSessionCookie(context.Response, configuration.UsesHttps);
                return Results.NoContent();
            });

        app.MapGet(
            "/api/auth/me",
            async (HttpContext context, CancellationToken cancellationToken) =>
            {
                bool ownerConfigured;
                try
                {
                    ownerConfigured = await authService
                        .IsOwnerConfiguredAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (DbException)
                {
                    return StoreUnavailable("The owner auth store is unavailable.");
                }

                string authMethod = configuration.DevNoAuth
                    ? "dev-no-auth"
                    : context.Items[HostAuthMiddleware.AuthMethodItemKey] as string ?? "session";
                return Results.Ok(new AuthSessionDto(
                    Authenticated: true,
                    AuthMode: configuration.DevNoAuth ? "dev-no-auth" : "owner",
                    AuthMethod: authMethod,
                    OwnerConfigured: ownerConfigured,
                    SetupRequired: !configuration.DevNoAuth && !ownerConfigured));
            });

        app.MapPost(
            "/api/setup/agent",
            async (
                CreateFirstAgentRequest request,
                AgentControlService control,
                IProviderSecretResolver secrets,
                CancellationToken cancellationToken) =>
            {
                if (authService.DevNoAuth)
                {
                    return Error(OwnerAuthError.SetupDisabled);
                }

                if (request is null)
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "The first Agent request is invalid."));
                }

                long budgetLimit = request.BudgetLimitUnits ?? HostOnboardingDefaults.DefaultFirstAgentBudgetUnits;
                if (budgetLimit is < 0 or > 1_000_000_000_000)
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "budgetLimitUnits must be a non-negative bounded integer."));
                }

                string name = string.IsNullOrWhiteSpace(request.Name)
                    ? HostPrompts.DefaultPersonaName
                    : request.Name.Trim();
                if (name.Length == 0 || name.Length > 128 || name.Any(char.IsControl))
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "The Agent name is invalid."));
                }

                AgentListResult existing = await control
                    .ListAgentsAsync(configuration.OwnerUserId, cancellationToken)
                    .ConfigureAwait(false);
                if (!existing.Succeeded)
                {
                    return ControlFailure(existing.Error);
                }

                if (existing.Agents.Count > 0)
                {
                    return Results.Json(
                        new ApiError(
                            "ExistingWorkspace",
                            "The workspace already has Agents; first-Agent setup is skipped."),
                        statusCode: StatusCodes.Status409Conflict);
                }

                ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(configuration, secrets);
                if (!readiness.Ready || configuration.Route is null)
                {
                    return Results.Json(
                        new ApiError("ProviderNotReady", readiness.Guidance),
                        statusCode: StatusCodes.Status409Conflict);
                }

                Guid agentId = Guid.NewGuid();
                string createCommandId = $"setup-{agentId:N}-create";
                DateTimeOffset now = DateTimeOffset.UtcNow;
                var model = new AgentModelConfiguration(
                    configuration.Route.Provider,
                    configuration.Route.ModelId,
                    configuration.Route.SecretKeyName);
                var grant = new GrantDefinition(
                    $"grant-{agentId:N}-model-completion",
                    configuration.Capability,
                    configuration.Operation,
                    configuration.Purpose,
                    ResourceScope.ForScope(configuration.ScopeId),
                    now.AddDays(HostOnboardingDefaults.FirstAgentGrantLifetimeDays),
                    ApprovalMode.PreApproved);
                var budget = new BudgetAllocationDefinition(BudgetCategory.UserInteraction, budgetLimit);
                var command = new CreateAgentCommand(
                    configuration.OwnerUserId,
                    agentId,
                    createCommandId,
                    name,
                    model,
                    [grant],
                    [budget]);

                AgentCommandResult created = await control
                    .CreateAgentAsync(command, cancellationToken)
                    .ConfigureAwait(false);
                if (!created.Succeeded || created.Agent is null)
                {
                    return ControlFailure(created.Error);
                }

                AgentSnapshot snapshot = created.Agent;
                if (snapshot.Status == AgentStatus.Paused)
                {
                    AgentCommandResult resumed = await control
                        .ChangeStatusAsync(
                            new ChangeAgentStatusCommand(
                                configuration.OwnerUserId,
                                agentId,
                                $"setup-{agentId:N}-resume",
                                snapshot.Version,
                                AgentControlOperation.Resume),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (!resumed.Succeeded || resumed.Agent is null)
                    {
                        return ControlFailure(resumed.Error);
                    }

                    snapshot = resumed.Agent;
                }

                return Results.Ok(new FirstAgentDto(
                    snapshot.AgentId,
                    snapshot.Name,
                    snapshot.Status.ToString(),
                    snapshot.Model.Provider,
                    snapshot.Model.Model,
                    budgetLimit,
                    snapshot.Grants
                        .Select(item => new GrantDto(
                            item.Capability,
                            item.Operation,
                            item.ExpiresAt,
                            item.Revoked))
                        .ToArray()));
            });
    }

    private static ProviderReadinessDto ToDto(ProviderReadiness readiness) =>
        new(
            readiness.Configured,
            readiness.RouteValid,
            readiness.SecretAvailable,
            readiness.Ready,
            readiness.Provider,
            readiness.Model,
            readiness.GuidanceKey,
            readiness.Guidance);

    private static IResult Error(OwnerAuthError error) => error switch
    {
        OwnerAuthError.InvalidRequest => Results.BadRequest(
            new ApiError("InvalidRequest", "The owner credential is invalid.")),
        OwnerAuthError.SetupDisabled => Results.Json(
            new ApiError("SetupDisabled", "Owner setup is disabled in explicit dev no-auth mode."),
            statusCode: StatusCodes.Status409Conflict),
        OwnerAuthError.AuthDisabled => Results.Json(
            new ApiError("AuthDisabled", "Owner login is disabled in explicit dev no-auth mode."),
            statusCode: StatusCodes.Status409Conflict),
        OwnerAuthError.SetupAlreadyCompleted => Results.Json(
            new ApiError("SetupAlreadyCompleted", "Owner setup is already complete."),
            statusCode: StatusCodes.Status409Conflict),
        OwnerAuthError.InvalidSetupCode => Results.BadRequest(
            new ApiError("InvalidSetupCode", "The setup code is invalid or expired.")),
        OwnerAuthError.OwnerNotConfigured => Results.Json(
            new ApiError("SetupRequired", "Owner setup has not been completed."),
            statusCode: StatusCodes.Status409Conflict),
        OwnerAuthError.InvalidCredentials => Results.Json(
            new ApiError("InvalidCredentials", "The owner credential is incorrect."),
            statusCode: StatusCodes.Status401Unauthorized),
        _ => StoreUnavailable("The owner auth store is unavailable."),
    };

    private static IResult ControlFailure(AgentControlError error) => error switch
    {
        AgentControlError.InvalidRequest or AgentControlError.ConfigurationInvalid =>
            Results.BadRequest(new ApiError("InvalidRequest", "The first Agent configuration is invalid.")),
        AgentControlError.AgentAlreadyExists or AgentControlError.IdempotencyConflict =>
            Results.Json(
                new ApiError("ExistingWorkspace", "The workspace already has Agents; first-Agent setup is skipped."),
                statusCode: StatusCodes.Status409Conflict),
        AgentControlError.StoreFailure =>
            StoreUnavailable("The Agent store is unavailable."),
        AgentControlError.Cancelled =>
            Results.BadRequest(new ApiError("Cancelled", "The request was cancelled.")),
        _ => Results.Json(
            new ApiError("AgentSetupFailed", "The first Agent could not be created."),
            statusCode: StatusCodes.Status500InternalServerError),
    };

    private static IResult TooManyRequests() =>
        Results.Json(
            new ApiError("TooManyRequests", "Too many failed authentication attempts."),
            statusCode: StatusCodes.Status429TooManyRequests);

    private static IResult StoreUnavailable(string message) =>
        Results.Json(
            new ApiError("StoreFailure", message),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
