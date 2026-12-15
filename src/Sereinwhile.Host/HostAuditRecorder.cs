using Sereinwhile.Persistence;

namespace Sereinwhile.Host;

public sealed class HostAuditUnavailableException : Exception
{
    public HostAuditUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed record HostAuditHandle(string AuditId, string OwnerUserId);

/// <summary>
/// Owner-scoped host audit recorder. Management mutations acquire an audit row
/// before the control-plane write so an unavailable audit store fails closed;
/// best-effort events (auth/tool/radar) never break the primary path.
/// </summary>
public sealed class HostAuditRecorder
{
    private readonly HostAuditStore _store;
    private readonly HostConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HostAuditRecorder> _logger;

    public HostAuditRecorder(
        HostAuditStore store,
        HostConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<HostAuditRecorder> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<HostAuditHandle> BeginRequiredAsync(
        Guid? agentId,
        string category,
        string action,
        string? targetKind,
        string? targetId,
        CancellationToken cancellationToken = default)
    {
        string auditId = $"audit-{Guid.NewGuid():N}";
        try
        {
            await _store.AppendAsync(
                new HostAuditRecord(
                    auditId,
                    _configuration.OwnerUserId,
                    agentId,
                    _timeProvider.GetUtcNow(),
                    category,
                    action,
                    targetKind,
                    targetId,
                    ResourcePrefix: null,
                    ToolClass: null,
                    Outcome: "Pending",
                    ErrorCode: null),
                cancellationToken).ConfigureAwait(false);
            return new HostAuditHandle(auditId, _configuration.OwnerUserId);
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException
            or ArgumentException
            or InvalidOperationException)
        {
            throw new HostAuditUnavailableException("The host audit store is unavailable.", exception);
        }
    }

    public async Task<HostAuditHandle> BeginRequiredAsync(
        Guid? agentId,
        string category,
        string action,
        string? targetKind,
        string? targetId,
        string? resourcePrefix,
        string? toolClass,
        CancellationToken cancellationToken = default)
    {
        string auditId = $"audit-{Guid.NewGuid():N}";
        try
        {
            await _store.AppendAsync(
                new HostAuditRecord(
                    auditId,
                    _configuration.OwnerUserId,
                    agentId,
                    _timeProvider.GetUtcNow(),
                    category,
                    action,
                    targetKind,
                    targetId,
                    resourcePrefix,
                    toolClass,
                    Outcome: "Pending",
                    ErrorCode: null),
                cancellationToken).ConfigureAwait(false);
            return new HostAuditHandle(auditId, _configuration.OwnerUserId);
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException
            or ArgumentException
            or InvalidOperationException)
        {
            throw new HostAuditUnavailableException("The host audit store is unavailable.", exception);
        }
    }

    public async Task CompleteRequiredAsync(
        HostAuditHandle handle,
        string outcome,
        string? errorCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        try
        {
            await _store.UpdateOutcomeAsync(
                handle.AuditId,
                handle.OwnerUserId,
                outcome,
                errorCode,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException
            or ArgumentException
            or InvalidOperationException)
        {
            throw new HostAuditUnavailableException("The host audit store is unavailable.", exception);
        }
    }

    public async Task CompleteBestEffortAsync(HostAuditHandle handle, string outcome, string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(handle);
        try
        {
            await _store.UpdateOutcomeAsync(
                handle.AuditId,
                handle.OwnerUserId,
                outcome,
                errorCode,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException
            or ArgumentException
            or InvalidOperationException)
        {
            _logger.LogWarning("Host audit outcome update failed for category record.");
        }
    }

    public async Task TryRecordAsync(
        Guid? agentId,
        string category,
        string action,
        string? targetKind,
        string? targetId,
        string? resourcePrefix,
        string? toolClass,
        string outcome,
        string? errorCode,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.AppendAsync(
                new HostAuditRecord(
                    $"audit-{Guid.NewGuid():N}",
                    _configuration.OwnerUserId,
                    agentId,
                    _timeProvider.GetUtcNow(),
                    category,
                    action,
                    targetKind,
                    targetId,
                    resourcePrefix,
                    toolClass,
                    outcome,
                    errorCode),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Host audit write was cancelled before completion.");
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException
            or ArgumentException
            or InvalidOperationException)
        {
            _logger.LogWarning("Host audit write failed for a best-effort event.");
        }
    }
}
