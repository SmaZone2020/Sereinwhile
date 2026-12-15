using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;
using Sereinwhile.Chat;
using Sereinwhile.Cognition;
using Sereinwhile.Cognition.Postgres;
using Sereinwhile.Communication.Postgres;
using Sereinwhile.ControlPlane;
using Sereinwhile.Evolution.Postgres;
using Sereinwhile.Exploration.Postgres;
using Sereinwhile.Host;
using Sereinwhile.Memory;
using Sereinwhile.Memory.Postgres;
using Sereinwhile.ModelProvider;
using Sereinwhile.Outbox;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;
using Sereinwhile.Profile.Postgres;
using Sereinwhile.Scheduler;
using Sereinwhile.Schema;
using Sereinwhile.Tasks;
using Sereinwhile.Tasks.Postgres;
using Sereinwhile.WorldModel.Postgres;

var configuration = HostConfiguration.Load();
HostPrompts prompts = HostPrompts.Load(configuration.PromptsRoot, AppContext.BaseDirectory);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

// Finish in-flight streams before the Compose stop grace (30s) sends SIGKILL.
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(20);
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 10_000_000;
    IPAddress address = string.Equals(configuration.BindAddress, "localhost", StringComparison.OrdinalIgnoreCase)
        ? IPAddress.Loopback
        : IPAddress.Parse(configuration.BindAddress);
    options.Listen(address, configuration.Port, listen =>
    {
        if (configuration.UsesHttps)
        {
            listen.UseHttps(configuration.TlsCertPath!, configuration.TlsCertPassword ?? string.Empty);
        }
    });
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddSingleton(configuration);
builder.Services.AddSingleton(configuration.Authorization);
builder.Services.AddSingleton(prompts);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(HostRateLimitOptions.FromConfiguration(configuration));
builder.Services.AddSingleton<HostRateLimiter>();
builder.Services.AddSingleton(new HostAuditStore(configuration.ConnectionString));
builder.Services.AddSingleton<HostAuditRecorder>();
builder.Services.AddSingleton(_ => new PostgresAutonomyStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresMotivationStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresToolCallRunStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresMemoryExtractionStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresPluginStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresMindStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresPromptStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresSkillStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresLabStore(configuration.ConnectionString));
builder.Services.AddSingleton<IPolicyClock, SystemPolicyClock>();
builder.Services.AddSingleton<IPolicyIdGenerator, GuidPolicyIdGenerator>();
builder.Services.AddSingleton(_ => new AgentControlStore(configuration.ConnectionString));
builder.Services.AddSingleton<IAgentControlStore>(services => services.GetRequiredService<AgentControlStore>());
builder.Services.AddSingleton(_ => new ExecutionLedgerStore(configuration.ConnectionString));
builder.Services.AddSingleton<IExecutionLedgerStore>(services => services.GetRequiredService<ExecutionLedgerStore>());
builder.Services.AddSingleton<IProviderSecretResolver, EnvironmentProviderSecretResolver>();
builder.Services.AddSingleton(_ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
builder.Services.AddSingleton<IModelProvider>(services =>
    new OpenAiCompatibleModelProvider(services.GetRequiredService<HttpClient>()));
builder.Services.AddSingleton<IProviderRouteResolver>(_ =>
    new ConfiguredProviderRouteResolver(configuration.Route is null ? [] : [configuration.Route]));
builder.Services.AddSingleton<ModelExecutionService>();
builder.Services.AddSingleton<AgentControlService>();
builder.Services.AddSingleton<IChatStore>(_ => new ChatStore(configuration.ConnectionString));
builder.Services.AddSingleton(new ChatModelOptions(configuration.ReasoningEffort, configuration.EffortOptions));
builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<IMemoryStore>(_ => new PostgresMemoryStore(configuration.ConnectionString));
builder.Services.AddSingleton<MemoryRetriever>();
builder.Services.AddSingleton<IChatContextSource, HostChatContextSource>();
builder.Services.AddSingleton(_ => new PostgresProfileStore(configuration.ConnectionString));
builder.Services.AddSingleton<IChatSystemPromptSource, HostChatSystemPromptSource>();
builder.Services.AddSingleton(_ => new PostgresWorldStore(configuration.ConnectionString));
builder.Services.AddSingleton<ITaskStore>(_ => new PostgresTaskStore(configuration.ConnectionString));
builder.Services.AddSingleton<DurableTaskService>();
builder.Services.AddSingleton(_ => new PostgresToolGrantStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new HostMcpRegistry(configuration));
builder.Services.AddSingleton(_ => new HostSkillCatalog(configuration));
builder.Services.AddSingleton(_ => new PostgresEvolutionStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresDiscoveryStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresRadarTopicStore(configuration.ConnectionString));
if (configuration.RadarIntervalSeconds is not null)
{
    builder.Services.AddHostedService<RadarHostedService>();
}
if (configuration.WorldWatchConfigFile is not null)
{
    builder.Services.AddHostedService<HostWorldWatcher>();
}
builder.Services.AddSingleton(_ => new PostgresInboxStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresCommunicationStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => new PostgresWorkspaceStore(configuration.ConnectionString));
builder.Services.AddSingleton(_ => HostWorkspaceCommandCatalog.Load(configuration.WorkspaceCommandsFile));
builder.Services.AddSingleton(new PostgresOutboxConsumer(configuration.ConnectionString, "host-inbox-projection"));
builder.Services.AddSingleton<HostEventPublisher>();
builder.Services.AddSingleton<HostInboxProjectionHandler>();
builder.Services.AddSingleton<IOutboxHandler>(services => services.GetRequiredService<HostInboxProjectionHandler>());
builder.Services.AddHostedService<HostOutboxHostedService>();
builder.Services.AddSingleton<ICognitiveStore>(_ => new PostgresCognitiveStore(configuration.ConnectionString));
builder.Services.AddSingleton<HostMotivatedConsciousnessWorker>();
builder.Services.AddSingleton<IConsciousnessWorker>(
    services => services.GetRequiredService<HostMotivatedConsciousnessWorker>());
builder.Services.AddSingleton(services => new CognitiveKernel(
    services.GetRequiredService<ICognitiveStore>(),
    new RuleBasedSubconsciousWorker(),
    services.GetRequiredService<IConsciousnessWorker>(),
    new RuleBasedDreamingWorker(),
    new GrantedExecutionWorker()));
builder.Services.AddSingleton<HostModelCognitionRunner>();
builder.Services.AddSingleton<HostToolCallingRunner>();
builder.Services.AddSingleton<HostMemoryExtractionRunner>();
if (configuration.CognitiveIntervalSeconds is not null)
{
    builder.Services.AddHostedService<CognitiveHostedService>();
}
if (configuration.MemoryExtractionIntervalSeconds is not null)
{
    builder.Services.AddHostedService<MemoryExtractionHostedService>();
}
if (configuration.DreamingIntervalSeconds is not null)
{
    builder.Services.AddSingleton<ISchedulerStore>(
        _ => new PostgresSchedulerStore(configuration.ConnectionString));
    builder.Services.AddHostedService<DreamingHostedService>();
}

builder.Services.AddSingleton<HostBootstrap>();

var app = builder.Build();

await HostSchemaMigrations.ApplyAsync(configuration.ConnectionString);
await HostTenant.EnsureTenantAsync(configuration.ConnectionString, configuration.OwnerUserId, default);
var chatStore = app.Services.GetRequiredService<IChatStore>();
// Recover settled provider completions before the stale-turn sweep. A recovered
// draft becomes a normal Completed turn; an unrecoverable draft stays for the
// operator report and must not be overwritten.
CompletionRecoveryResult recovered = await chatStore.RecoverCompletionDraftsAsync();
if (recovered.Recovered + recovered.Removed + recovered.Conflicts + recovered.Failed > 0)
{
    Console.WriteLine(
        $"Completion drafts: recovered={recovered.Recovered}, removed={recovered.Removed}, "
        + $"conflicts={recovered.Conflicts}, failed={recovered.Failed}.");
}

// The Host is a single local process and has not accepted a request yet, so no
// pending turn can still be executing. Every pending turn is an orphan left by a
// stopped process and is marked interrupted without releasing its reservation.
int stale = await chatStore.FailStaleTurnsAsync(DateTimeOffset.MaxValue);
if (stale > 0)
{
    Console.WriteLine($"Marked {stale} interrupted chat turn(s); their reservations remain held.");
}

await app.Services.GetRequiredService<HostBootstrap>().RunAsync(configuration);

var ownerAuthStore = new OwnerAuthStore(configuration.ConnectionString);
SetupCodeChallenge? setupChallenge = null;
if (!configuration.DevNoAuth
    && !await ownerAuthStore.HasCredentialAsync(configuration.OwnerUserId).ConfigureAwait(false))
{
    setupChallenge = SetupCodeChallenge.Create(TimeProvider.System);
}
var ownerAuth = new OwnerAuthService(
    configuration.OwnerUserId,
    ownerAuthStore,
    TimeProvider.System,
    configuration.DevNoAuth,
    setupChallenge);

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

if (!configuration.DevNoAuth)
{
    var authLimiter = new AuthFailureLimiter();
    app.Use((context, next) =>
        HostAuthMiddleware.InvokeAsync(context, next, configuration, ownerAuth, authLimiter));
}

MapChatEndpoints(app, configuration);
MapMemoryEndpoints(app, configuration);
HostProfileEndpoints.Map(app, configuration);
HostWorldEndpoints.Map(app, configuration);
HostTaskEndpoints.Map(app, configuration);
HostEvolutionEndpoints.Map(app, configuration);
HostRadarEndpoints.Map(app, configuration, ownerAuth);
HostCognitionEndpoints.Map(app, configuration);
HostAutonomyEndpoints.Map(app, configuration, ownerAuth);
HostInboxEndpoints.Map(app, configuration, ownerAuth);
HostCommunicationEndpoints.Map(app, configuration, ownerAuth);
HostWorkspaceEndpoints.Map(
    app,
    configuration,
    ownerAuth,
    app.Services.GetRequiredService<HostWorkspaceCommandCatalog>());
HostToolEndpoints.Map(app, configuration);
HostToolCallingEndpoints.Map(app, configuration, ownerAuth);
HostMemoryExtractionEndpoints.Map(app, configuration, ownerAuth);
HostPluginEndpoints.Map(app, configuration, ownerAuth);
HostMindStudioEndpoints.MapMind(app, configuration, ownerAuth);
HostMindStudioEndpoints.MapPrompts(app, configuration, ownerAuth, prompts);
HostSkillStudioEndpoints.Map(app, configuration, ownerAuth);
HostSkillStudioEndpoints.MapLab(app, configuration, ownerAuth);
HostManagementEndpoints.Map(app, configuration, ownerAuth);
HostOperationsEndpoints.Map(app, configuration, ownerAuth);
HostAuthEndpoints.Map(app, configuration, ownerAuth, new AuthFailureLimiter());

string webRoot = Path.IsPathRooted(configuration.WebRoot)
    ? configuration.WebRoot
    : Path.Combine(app.Environment.ContentRootPath, configuration.WebRoot);
if (Directory.Exists(webRoot))
{
    var fileProvider = new PhysicalFileProvider(webRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
    app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = fileProvider });
}
else
{
    Console.WriteLine($"Web root not found at {webRoot}; serving API only.");
}

string bindBoundary = configuration.DevNoAuth
    ? "explicit dev no-auth test mode"
    : configuration.AllowRemote
        ? $"remote single-owner profile (owner session/token required{(configuration.UsesHttps ? ", TLS" : string.Empty)})"
        : configuration.AllowContainerBind
            ? "owner auth required; container bind opt-in active; publish only to a loopback host interface"
            : "owner auth required; loopback only";
Console.WriteLine(
    $"Sereinwhile host listening on {configuration.ListenUrl} ({bindBoundary}, single local owner).");
Console.WriteLine(
    configuration.Route is null
        ? "No trusted provider route is configured; chat requests will fail closed."
        : "A trusted provider route is configured; credential value is read only at call time.");
Console.WriteLine(
    prompts.IsAvailable
        ? "The reviewed prompt catalog is loaded; only English runtime templates are read."
        : "No prompt catalog was found; chat uses stored profile data only.");
if (ownerAuth.SetupChallenge is { } challenge)
{
    Console.WriteLine(
        "Owner setup is required. One-time setup code (single use, expires in 15 minutes):");
    Console.WriteLine(challenge.Code);
    Console.WriteLine(
        "Use the setup flow once to establish the owner credential; the code is not printed again. "
        + "Restart the Host if it expires or locks.");
}

await app.RunAsync();

static void MapChatEndpoints(WebApplication app, HostConfiguration configuration)
{
    app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

    app.MapGet("/api/chat/capabilities", () =>
        Results.Ok(new ChatCapabilitiesDto(
            configuration.ImageInputEnabled,
            ChatImage.MaximumPerMessage,
            ChatImage.MaximumBytes,
            ChatImage.AllowedMediaTypes,
            configuration.ReasoningEffort,
            configuration.EffortOptions)));

    app.MapGet("/api/host", () =>
        Results.Ok(new HostDto(
            "local",
            configuration.DevNoAuth
                ? "dev-no-auth"
                : configuration.UsesHttps
                    ? configuration.AccessToken is not null
                        ? "owner-session+token-basic-tls"
                        : "owner-session-tls"
                    : configuration.AccessToken is not null
                        ? "owner-session+token-basic"
                        : "owner-session",
            "single-owner")));

    app.MapGet("/api/roster", async (ChatService chat, CancellationToken cancellationToken) =>
    {
        ChatAgentListResult result = await chat.ListAgentsAsync(configuration.OwnerUserId, cancellationToken);
        return result.Succeeded
            ? Results.Ok(new RosterDto(result.Agents.Select(DtoMapper.FromAgent).ToArray()))
            : Error(result.Error);
    });

    app.MapGet(
        "/api/agents/{agentId:guid}/conversations",
        async (Guid agentId, ChatService chat, CancellationToken cancellationToken) =>
        {
            ConversationListResult result = await chat.ListConversationsAsync(
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            return result.Succeeded
                ? Results.Ok(result.Conversations.Select(DtoMapper.FromSummary).ToArray())
                : Error(result.Error);
        });

    app.MapPost(
        "/api/agents/{agentId:guid}/conversations",
        async (
            Guid agentId,
            CreateConversationRequest request,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            CreateConversationResult result = await chat.CreateConversationAsync(
                new CreateConversationCommand(
                    configuration.OwnerUserId,
                    agentId,
                    request.ConversationId,
                    request.Title),
                cancellationToken);
            return result.Succeeded && result.Conversation is not null
                ? Results.Ok(DtoMapper.FromSnapshot(
                    new ConversationSnapshot(result.Conversation, [], null)))
                : Error(result.Error);
        });

    app.MapGet(
        "/api/conversations/{conversationId:guid}",
        async (Guid conversationId, ChatService chat, CancellationToken cancellationToken) =>
        {
            ConversationReadResult result = await chat.GetConversationAsync(
                configuration.OwnerUserId,
                conversationId,
                cancellationToken);
            return result.Found && result.Snapshot is not null
                ? Results.Ok(DtoMapper.FromSnapshot(result.Snapshot))
                : Error(result.Error);
        });

    app.MapGet(
        "/api/conversations/{conversationId:guid}/messages/{messageId:guid}/images/{imageId:guid}",
        async (
            HttpContext context,
            Guid conversationId,
            Guid messageId,
            Guid imageId,
            ChatService chat) =>
        {
            ChatImageReadResult result = await chat.GetMessageImageAsync(
                configuration.OwnerUserId,
                conversationId,
                messageId,
                imageId,
                context.RequestAborted);
            if (!result.Found || result.Image is null)
            {
                await WriteErrorAsync(context, result.Error);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = result.Image.MediaType;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.ContentLength = result.Image.Data.Length;
            await context.Response.Body.WriteAsync(result.Image.Data, context.RequestAborted);
        });

    app.MapGet(
        "/api/agents/{agentId:guid}/budget",
        async (Guid agentId, ChatService chat, CancellationToken cancellationToken) =>
        {
            ChatBudgetResult result = await chat.GetBudgetAsync(
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (!result.Succeeded)
            {
                return Error(result.Error);
            }

            return Results.Ok(new BudgetResponseDto(
                result.Budget is null ? null : DtoMapper.FromBudget(result.Budget)));
        });

    app.MapPost(
        "/api/conversations/{conversationId:guid}/messages",
        async (
            HttpContext context,
            Guid conversationId,
            SendMessageRequest request,
            ChatService chat,
            HostConfiguration options,
            HostRateLimiter rateLimiter) =>
        {
            if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ChatSend) is { } limited)
            {
                await limited.ExecuteAsync(context);
                return;
            }

            if (!options.TryValidateReasoningEffort(request.ReasoningEffort, out string? reasoningEffort, out string? effortError))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(
                    new ApiError("InvalidRequest", effortError ?? "The reasoning effort is invalid."),
                    context.RequestAborted);
                return;
            }

            List<ModelImage>? images = null;
            if (request.Images is { Count: > 0 })
            {
                if (!options.ImageInputEnabled)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(
                        new ApiError("InvalidRequest", "Image input is not enabled for this Host."),
                        context.RequestAborted);
                    return;
                }

                if (request.Images.Count > ChatImage.MaximumPerMessage)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(
                        new ApiError("InvalidRequest", "Too many images."),
                        context.RequestAborted);
                    return;
                }

                images = new List<ModelImage>(request.Images.Count);
                foreach (ChatImageInput image in request.Images)
                {
                    if (image is null
                        || !ChatImage.TryCreateImage(
                            Guid.NewGuid(),
                            image.MediaType,
                            image.Base64Data,
                            out _,
                            out _)
                        || !ModelImage.TryCreate(image.MediaType, image.Base64Data, out ModelImage? validated)
                        || validated is null)
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        await context.Response.WriteAsJsonAsync(
                            new ApiError("InvalidRequest", "An image is invalid."),
                            context.RequestAborted);
                        return;
                    }

                    images.Add(validated);
                }
            }

            ConversationReadResult preflight = await chat.GetConversationAsync(
                options.OwnerUserId,
                conversationId,
                context.RequestAborted);
            if (!preflight.Found)
            {
                await WriteErrorAsync(context, preflight.Error);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache, no-store";
            context.Response.Headers["X-Accel-Buffering"] = "no";
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            var command = new SendMessageCommand(
                options.OwnerUserId,
                conversationId,
                request.MessageId,
                request.Text,
                request.IdempotencyKey,
                options.Deadline,
                options.MaxOutputTokens,
                images,
                reasoningEffort);
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            };
            try
            {
                await foreach (ChatStreamEvent streamEvent in chat.SendAsync(command, context.RequestAborted))
                {
                    string json = JsonSerializer.Serialize(ChatEventDto.From(streamEvent), jsonOptions);
                    await context.Response.WriteAsync($"data: {json}\n\n", context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client stopped or disconnected. ChatService finalizes the
                // pending turn as cancelled without persisting assistant output.
            }
            catch (IOException)
            {
                // The response stream closed. The chat iterator was disposed and
                // finalized the turn without persisting assistant output.
            }
        });
}

static void MapMemoryEndpoints(WebApplication app, HostConfiguration configuration)
{
    app.MapGet(
        "/api/agents/{agentId:guid}/memory",
        async (
            Guid agentId,
            string? query,
            string? subject,
            string? predicate,
            int? limit,
            int? maxCharacters,
            DateTimeOffset? at,
            IMemoryStore memory,
            MemoryRetriever retriever,
            AgentControlService control,
            CancellationToken cancellationToken) =>
        {
            IResult? missing = await RequireAgentAsync(
                control,
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (missing is not null)
            {
                return missing;
            }

            var request = new MemoryRetrievalRequest(
                configuration.OwnerUserId,
                agentId,
                at ?? DateTimeOffset.UtcNow,
                subject,
                predicate,
                query,
                limit ?? 12,
                maxCharacters ?? 8_000);
            MemoryRetrievalResult result = await retriever
                .RetrieveAsync(memory, request, cancellationToken);
            return result.Error == MemoryError.None
                ? Results.Ok(new MemoryRecallDto(
                    result.Hits.Select(MemoryDtoMapper.FromHit).ToArray(),
                    result.Considered))
                : Results.BadRequest(new ApiError(
                    "InvalidRequest",
                    result.Detail ?? "The memory query is invalid."));
        });

    app.MapPost(
        "/api/agents/{agentId:guid}/memory",
        async (
            Guid agentId,
            RememberMemoryRequest request,
            IMemoryStore memory,
            AgentControlService control,
            CancellationToken cancellationToken) =>
        {
            IResult? missing = await RequireAgentAsync(
                control,
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (missing is not null)
            {
                return missing;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var candidate = new MemoryCandidate(
                request.MemoryId ?? Guid.NewGuid(),
                configuration.OwnerUserId,
                agentId,
                request.Subject,
                request.Predicate,
                request.Value,
                request.ValidFrom ?? now,
                request.ValidUntil,
                new MemorySource(
                    request.SourceId,
                    request.SourceKind,
                    request.SourceReference,
                    now,
                    request.Confidence),
                request.DerivedFrom);
            MemoryWriteResult result = await memory.RememberAsync(candidate, now, cancellationToken);
            return result.Error switch
            {
                MemoryError.None when result.Fact is not null =>
                    Results.Ok(new MemoryWriteDto(MemoryDtoMapper.FromFact(result.Fact), null)),
                MemoryError.Duplicate when result.Fact is not null =>
                    Results.Conflict(new MemoryWriteDto(MemoryDtoMapper.FromFact(result.Fact), null)),
                MemoryError.Conflict when result.Conflict is not null =>
                    Results.Conflict(new MemoryWriteDto(null, MemoryDtoMapper.FromFact(result.Conflict))),
                _ => Results.BadRequest(new ApiError("InvalidRequest", "The memory fact is invalid.")),
            };
        });

    app.MapPost(
        "/api/agents/{agentId:guid}/memory/{memoryId:guid}/exclude",
        async (
            Guid agentId,
            Guid memoryId,
            ExcludeMemoryRequest request,
            IMemoryStore memory,
            AgentControlService control,
            CancellationToken cancellationToken) =>
        {
            IResult? missing = await RequireAgentAsync(
                control,
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (missing is not null)
            {
                return missing;
            }

            MemoryActionResult result = await memory.ExcludeAsync(
                configuration.OwnerUserId,
                agentId,
                memoryId,
                request.Until,
                DateTimeOffset.UtcNow,
                cancellationToken);
            return MemoryAction(result);
        });

    app.MapPost(
        "/api/agents/{agentId:guid}/memory/{memoryId:guid}/delete",
        async (
            Guid agentId,
            Guid memoryId,
            IMemoryStore memory,
            AgentControlService control,
            CancellationToken cancellationToken) =>
        {
            IResult? missing = await RequireAgentAsync(
                control,
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (missing is not null)
            {
                return missing;
            }

            MemoryActionResult result = await memory.DeleteAsync(
                configuration.OwnerUserId,
                agentId,
                memoryId,
                DateTimeOffset.UtcNow,
                cancellationToken);
            return MemoryAction(result);
        });

    app.MapPost(
        "/api/agents/{agentId:guid}/memory/{memoryId:guid}/supersede",
        async (
            Guid agentId,
            Guid memoryId,
            IMemoryStore memory,
            AgentControlService control,
            CancellationToken cancellationToken) =>
        {
            IResult? missing = await RequireAgentAsync(
                control,
                configuration.OwnerUserId,
                agentId,
                cancellationToken);
            if (missing is not null)
            {
                return missing;
            }

            MemoryActionResult result = await memory.SupersedeAsync(
                configuration.OwnerUserId,
                agentId,
                memoryId,
                DateTimeOffset.UtcNow,
                cancellationToken);
            return MemoryAction(result);
        });
}

static async Task<IResult?> RequireAgentAsync(
    AgentControlService control,
    string ownerUserId,
    Guid agentId,
    CancellationToken cancellationToken)
{
    (_, IResult? error) = await HostAgentGuard.RequireAsync(
        control,
        ownerUserId,
        agentId,
        cancellationToken);
    return error;
}

static IResult MemoryAction(MemoryActionResult result) =>
    result.Error switch
    {
        MemoryError.None => Results.NoContent(),
        MemoryError.NotFound => Results.NotFound(
            new ApiError("NotFound", "The memory fact was not found.")),
        _ => Results.BadRequest(new ApiError("InvalidRequest", "The memory request is invalid.")),
    };

static IResult Error(ChatErrorCode error)
{
    string message = ErrorMessage(error);
    return error switch
    {
        ChatErrorCode.AgentNotFound or ChatErrorCode.ConversationNotFound or ChatErrorCode.ImageNotFound =>
            Results.NotFound(new ApiError(error.ToString(), message)),
        ChatErrorCode.InvalidRequest or ChatErrorCode.ContextTooLong =>
            Results.BadRequest(new ApiError(error.ToString(), message)),
        ChatErrorCode.ConversationRevoked or ChatErrorCode.IdempotencyConflict
            or ChatErrorCode.TurnInProgress or ChatErrorCode.AgentPaused
            or ChatErrorCode.AgentRevoked =>
            Results.Conflict(new ApiError(error.ToString(), message)),
        ChatErrorCode.StoreFailure =>
            Results.Json(new ApiError(error.ToString(), message), statusCode: StatusCodes.Status503ServiceUnavailable),
        ChatErrorCode.Cancelled =>
            Results.BadRequest(new ApiError(error.ToString(), message)),
        _ => Results.Json(new ApiError(error.ToString(), message), statusCode: StatusCodes.Status500InternalServerError),
    };
}

static async Task WriteErrorAsync(HttpContext context, ChatErrorCode error)
{
    IResult result = Error(error);
    await result.ExecuteAsync(context);
}

static string ErrorMessage(ChatErrorCode error) => error switch
{
    ChatErrorCode.InvalidRequest => "The request is invalid.",
    ChatErrorCode.AgentNotFound => "The Agent was not found.",
    ChatErrorCode.AgentPaused => "The Agent is paused.",
    ChatErrorCode.AgentRevoked => "The Agent is revoked.",
    ChatErrorCode.ConversationNotFound => "The conversation was not found.",
    ChatErrorCode.ImageNotFound => "The image was not found.",
    ChatErrorCode.ConversationRevoked => "The Agent is revoked; no new conversation can start.",
    ChatErrorCode.ContextTooLong => "The conversation is too long for the configured context.",
    ChatErrorCode.TurnInProgress => "A turn with this request key is already in progress.",
    ChatErrorCode.IdempotencyConflict => "The request key conflicts with an existing turn.",
    ChatErrorCode.ConfigurationUnavailable =>
        "The host provider is not configured or ready. Configure the host-side provider route and credential, then retry.",
    ChatErrorCode.PolicyDenied => "The capability policy denied the request.",
    ChatErrorCode.BudgetDenied => "The hard budget denied the request.",
    ChatErrorCode.ProviderFailure => "The provider call failed.",
    ChatErrorCode.EmptyResponse => "The provider completed without assistant text.",
    ChatErrorCode.Interrupted => "The stream ended before a validated completion.",
    ChatErrorCode.Cancelled => "The request was cancelled.",
    ChatErrorCode.DeadlineExceeded => "The provider deadline elapsed.",
    ChatErrorCode.StoreFailure => "The chat store is unavailable.",
    _ => "The request failed.",
};
