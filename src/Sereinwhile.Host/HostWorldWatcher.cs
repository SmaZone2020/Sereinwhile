using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Workspace;
using Sereinwhile.WorldModel;
using Sereinwhile.WorldModel.Postgres;

namespace Sereinwhile.Host;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HostWorldWatchConfig(
    string Id,
    Guid AgentId,
    string ProjectId,
    string RootPath,
    IReadOnlyList<string> RelativePrefixes,
    IReadOnlyList<string>? IncludeExtensions = null,
    bool Recursive = true);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HostWorldWatchConfigFile(IReadOnlyList<HostWorldWatchConfig> Watches);

/// <summary>
/// Opt-in read-only local file watcher. Each watched directory is bound to one
/// Agent/project through the Workspace authorization core (Read operation only,
/// explicit relative prefixes, no reparse points, bounded file size) and emits
/// hashed World Model file events. It never reads file content into prompts,
/// logs, memory or tools, never executes anything, and skips paused/revoked
/// Agents.
/// </summary>
public sealed class HostWorldWatcher : BackgroundService
{
    private const long MaximumHashedFileBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly PostgresWorldStore _world;
    private readonly AgentControlService _control;
    private readonly PostgresAutonomyStore _autonomy;
    private readonly HostConfiguration _configuration;
    private readonly ILogger<HostWorldWatcher> _logger;
    private readonly List<WatchRuntime> _watches = [];
    private readonly Channel<FileSignal> _signals = Channel.CreateBounded<FileSignal>(
        new BoundedChannelOptions(1_024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

    public HostWorldWatcher(
        PostgresWorldStore world,
        AgentControlService control,
        PostgresAutonomyStore autonomy,
        HostConfiguration configuration,
        ILogger<HostWorldWatcher> logger)
    {
        _world = world;
        _control = control;
        _autonomy = autonomy;
        _configuration = configuration;
        _logger = logger;
        if (configuration.WorldWatchConfigFile is null)
        {
            return;
        }

        LoadWatches(configuration.WorldWatchConfigFile);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_watches.Count == 0)
        {
            return;
        }

        var watchers = new List<FileSystemWatcher>(_watches.Count);
        try
        {
            foreach (WatchRuntime watch in _watches)
            {
                var watcher = new FileSystemWatcher(watch.FullRoot)
                {
                    IncludeSubdirectories = watch.Config.Recursive,
                    NotifyFilter = NotifyFilters.FileName
                        | NotifyFilters.LastWrite
                        | NotifyFilters.Size
                        | NotifyFilters.CreationTime,
                    Filter = "*",
                    InternalBufferSize = 32_768,
                };
                watcher.Created += (_, args) => Enqueue(watch, args.FullPath, "created");
                watcher.Changed += (_, args) => Enqueue(watch, args.FullPath, "modified");
                watcher.Deleted += (_, args) => Enqueue(watch, args.FullPath, "deleted");
                watcher.Renamed += (_, args) =>
                {
                    Enqueue(watch, args.OldFullPath, "deleted");
                    Enqueue(watch, args.FullPath, "created");
                };
                watcher.Error += (_, _) =>
                    _logger.LogWarning("World watcher buffer error for watch {WatchId}.", watch.Config.Id);
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }

            await foreach (FileSignal signal in _signals.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await HandleAsync(signal, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (NpgsqlException)
                {
                    _logger.LogWarning("World watcher skipped a change because storage is unavailable.");
                }
                catch (IOException)
                {
                    _logger.LogWarning("World watcher skipped a change that could not be read.");
                }
                catch (UnauthorizedAccessException)
                {
                    _logger.LogWarning("World watcher skipped a change that was not accessible.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            foreach (FileSystemWatcher watcher in watchers)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
        }
    }

    private void Enqueue(WatchRuntime watch, string fullPath, string kind)
    {
        _signals.Writer.TryWrite(new FileSignal(watch, fullPath, kind));
    }

    private async Task HandleAsync(FileSignal signal, CancellationToken cancellationToken)
    {
        WatchRuntime watch = signal.Watch;
        AgentReadResult agent = await _control
            .GetAgentAsync(_configuration.OwnerUserId, watch.Config.AgentId, cancellationToken)
            .ConfigureAwait(false);
        if (!agent.Found || agent.Agent?.Status != AgentStatus.Available)
        {
            return;
        }

        AgentAutonomyState autonomy = await _autonomy
            .GetAsync(_configuration.OwnerUserId, watch.Config.AgentId, cancellationToken)
            .ConfigureAwait(false);
        if (!autonomy.Settings.WorldWatch)
        {
            return;
        }

        string root = watch.FullRoot;
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(signal.FullPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        string rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string relative = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        if (relative.Length == 0 || relative.StartsWith("../", StringComparison.Ordinal) || relative == "..")
        {
            return;
        }

        if (watch.Extensions.Count > 0
            && !watch.Extensions.Contains(Path.GetExtension(relative), StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        if (Directory.Exists(fullPath) || !IsSafeNoReparse(root, fullPath))
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        WorkspaceAuthorization authorization = watch.Workspace.Authorize(
            watch.Grant,
            new WorkspaceRequest(
                _configuration.OwnerUserId,
                watch.Config.AgentId,
                WorkspaceOperation.Read,
                relative),
            now);
        if (authorization.Decision != WorkspaceDecision.Allowed || authorization.NormalizedPath is null)
        {
            return;
        }

        string hash;
        if (signal.Kind == "deleted")
        {
            if (File.Exists(fullPath))
            {
                return;
            }

            hash = Convert.ToHexStringLower(
                SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"deleted:{relative}")));
        }
        else
        {
            if (!File.Exists(fullPath))
            {
                return;
            }

            var info = new FileInfo(fullPath);
            if (info.Length > MaximumHashedFileBytes)
            {
                return;
            }

            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 8_192,
                useAsync: true);
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }

        var scope = new WorldScope(_configuration.OwnerUserId, watch.Config.AgentId, watch.Config.ProjectId);
        IReadOnlyList<WorldClaim> active = await _world
            .RecallAsync(scope, now, authorization.NormalizedPath, "file.event", cancellationToken)
            .ConfigureAwait(false);
        foreach (WorldClaim claim in active)
        {
            DateTimeOffset supersedeAt = now <= claim.ValidFrom ? claim.ValidFrom.AddTicks(1) : now;
            await _world.SupersedeAsync(claim.ClaimId, scope, supersedeAt, cancellationToken).ConfigureAwait(false);
        }

        var fileEvent = new WorldFileEvent(
            Guid.NewGuid(),
            scope,
            authorization.NormalizedPath,
            signal.Kind,
            hash,
            now,
            ValidUntil: null);
        await _world.IngestFileEventAsync(fileEvent, now, cancellationToken).ConfigureAwait(false);
    }

    private void LoadWatches(string configPath)
    {
        string path = Path.GetFullPath(configPath);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException("The configured world watch file does not exist.");
        }

        var info = new FileInfo(path);
        if (info.Length > 262_144)
        {
            throw new InvalidOperationException("The configured world watch file is too large.");
        }

        HostWorldWatchConfigFile? file;
        try
        {
            file = JsonSerializer.Deserialize<HostWorldWatchConfigFile>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The configured world watch file is invalid.");
        }

        if (file?.Watches is null || file.Watches.Count > 8)
        {
            throw new InvalidOperationException("The configured world watch file is invalid.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (HostWorldWatchConfig config in file.Watches)
        {
            if (config is null
                || !IsWatchId(config.Id)
                || !ids.Add(config.Id)
                || config.AgentId == Guid.Empty
                || string.IsNullOrWhiteSpace(config.ProjectId)
                || config.ProjectId.Length > 128
                || config.ProjectId.Any(char.IsControl)
                || string.IsNullOrWhiteSpace(config.RootPath)
                || config.RootPath.Length > 512
                || config.RootPath.Any(char.IsControl)
                || config.RelativePrefixes is null
                || config.RelativePrefixes.Count is 0 or > 16
                || config.RelativePrefixes.Any(prefix => prefix is null || prefix.Length > 512 || prefix.Any(char.IsControl))
                || (config.IncludeExtensions is not null
                    && (config.IncludeExtensions.Count > 16
                        || config.IncludeExtensions.Any(extension =>
                            extension is null
                            || extension.Length is < 2 or > 16
                            || extension[0] != '.'
                            || extension.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character))))))
            {
                throw new InvalidOperationException("The configured world watch entry is invalid.");
            }

            string fullRoot;
            try
            {
                fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.RootPath));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidOperationException("The configured world watch root is invalid.");
            }

            if (!Directory.Exists(fullRoot) || HasReparsePoint(fullRoot))
            {
                throw new InvalidOperationException("The configured world watch root must be an existing non-link directory.");
            }

            WorkspaceRuntime workspace;
            WorkspaceGrant grant;
            try
            {
                workspace = new WorkspaceRuntime(new WorkspaceScope(
                    $"world-watch-{config.Id}",
                    fullRoot,
                    config.RelativePrefixes.ToArray(),
                    new HashSet<WorkspaceOperation> { WorkspaceOperation.Read }));
                grant = workspace.Issue(
                    Guid.NewGuid(),
                    _configuration.OwnerUserId,
                    config.AgentId,
                    config.RelativePrefixes.ToArray(),
                    new HashSet<WorkspaceOperation> { WorkspaceOperation.Read },
                    now);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("The configured world watch workspace is invalid.");
            }

            _watches.Add(new WatchRuntime(
                config,
                fullRoot,
                workspace,
                grant,
                (config.IncludeExtensions ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase)));
        }
    }

    private static bool IsSafeNoReparse(string root, string fullPath)
    {
        if (HasReparsePoint(root))
        {
            return false;
        }

        string current = root;
        string relative = Path.GetRelativePath(root, fullPath);
        foreach (string segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (HasReparsePoint(current))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException
            or IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsWatchId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private sealed record WatchRuntime(
        HostWorldWatchConfig Config,
        string FullRoot,
        WorkspaceRuntime Workspace,
        WorkspaceGrant Grant,
        HashSet<string> Extensions);

    private sealed record FileSignal(WatchRuntime Watch, string FullPath, string Kind);
}
