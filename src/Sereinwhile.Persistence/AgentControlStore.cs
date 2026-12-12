using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace Sereinwhile.Persistence;

/// <summary>
/// EF Core PostgreSQL adapter for the Agent control plane. Every session owns one
/// database transaction; the Agent row, command receipt and audit row commit
/// together. No connection string, SQL parameter or credential is ever logged or
/// placed in an exception message.
/// </summary>
public sealed class AgentControlStore : IAgentControlStore
{
    private readonly DbContextOptions<AgentControlDbContext> _options;

    public AgentControlStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(
                connectionString,
                migrations => migrations.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
            .Options;
    }

    /// <summary>
    /// Applies the EF Core migration. Safe to call on every start; EF Core records
    /// applied migrations and skips them.
    /// </summary>
    public static async Task MigrateAsync(
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(
                connectionString,
                migrations => migrations.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
            .Options;
        await using var context = new AgentControlDbContext(options);
        await context.Database.MigrateAsync(cancellationToken);
    }

    public async Task<IAgentControlSession> OpenSessionAsync(CancellationToken cancellationToken = default)
    {
        var context = new AgentControlDbContext(_options);
        var opened = false;
        try
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            opened = true;
            return new Session(context, transaction);
        }
        catch (Exception exception) when (IsStoreUnavailable(exception))
        {
            throw new AgentControlStoreException("The control-plane store is unavailable.", exception);
        }
        finally
        {
            if (!opened)
            {
                await context.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Classifies a failure raised while opening the session. Database exceptions
    /// are store failures. The EF/Npgsql provider also wraps a connection failure
    /// in an <see cref="InvalidOperationException"/> whose inner exception is the
    /// database exception; only that wrapper is treated as an outage. A plain
    /// programming <see cref="InvalidOperationException"/> must propagate so it is
    /// not mislabeled as a store outage.
    /// </summary>
    internal static bool IsStoreUnavailable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is DbException
            || (exception is InvalidOperationException && exception.InnerException is DbException);
    }

    private sealed class Session : IAgentControlSession
    {
        private readonly AgentControlDbContext _context;
        private readonly IDbContextTransaction _transaction;
        private bool _completed;

        public Session(AgentControlDbContext context, IDbContextTransaction transaction)
        {
            _context = context;
            _transaction = transaction;
        }

        public Task<AgentSnapshot?> ReadAgentAsync(
            string ownerUserId,
            Guid agentId,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                AgentInstanceRow? row = await _context.Agents
                    .AsNoTracking()
                    .Include(agent => agent.Grants)
                    .Include(agent => agent.Budgets)
                    .SingleOrDefaultAsync(
                        agent => agent.OwnerUserId == ownerUserId && agent.AgentId == agentId,
                        cancellationToken);
                return row is null ? null : MapAgent(row);
            });

        public Task<IReadOnlyList<AgentSnapshot>> ReadAgentsAsync(
            string ownerUserId,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                List<AgentInstanceRow> rows = await _context.Agents
                    .AsNoTracking()
                    .Include(agent => agent.Grants)
                    .Include(agent => agent.Budgets)
                    .Where(agent => agent.OwnerUserId == ownerUserId)
                    .OrderBy(agent => agent.Name)
                    .ThenBy(agent => agent.AgentId)
                    .ToListAsync(cancellationToken);
                return (IReadOnlyList<AgentSnapshot>)rows.Select(MapAgent).ToArray();
            });

        public Task<CommandReceipt?> ReadReceiptAsync(
            string ownerUserId,
            Guid agentId,
            string commandId,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                AgentCommandReceiptRow? row = await _context.Receipts
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        receipt => receipt.OwnerUserId == ownerUserId
                            && receipt.AgentId == agentId
                            && receipt.CommandId == commandId,
                        cancellationToken);
                return row is null
                    ? null
                    : new CommandReceipt(
                        row.OwnerUserId,
                        row.AgentId,
                        row.CommandId,
                        row.CommandType,
                        row.PayloadHash,
                        row.ResultVersion,
                        row.RecordedAt);
            });

        public Task<bool> TryInsertAgentAsync(
            AgentSnapshot agent,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                int inserted = await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO sereinwhile.agent_instance
                        (owner_user_id, agent_id, name, status, version, policy_version,
                         model_provider, model_id, secret_key_name, created_at, updated_at)
                    VALUES
                        ({agent.OwnerUserId}, {agent.AgentId}, {agent.Name}, {agent.Status.ToString()},
                         {agent.Version}, {agent.PolicyVersion}, {agent.Model.Provider},
                         {agent.Model.Model}, {agent.Model.SecretKeyName},
                         {agent.CreatedAt}, {agent.UpdatedAt})
                    ON CONFLICT (owner_user_id, agent_id) DO NOTHING
                    """,
                    cancellationToken);
                if (inserted == 0)
                {
                    return false;
                }

                _context.Grants.AddRange(agent.Grants.Select(grant => new AgentGrantRow
                {
                    OwnerUserId = agent.OwnerUserId,
                    AgentId = agent.AgentId,
                    GrantId = grant.GrantId,
                    Capability = grant.Capability,
                    Operation = grant.Operation,
                    Purpose = grant.Purpose,
                    ScopeKind = ScopeKindText(grant.Scope.Kind),
                    ScopeId = grant.Scope.ScopeId,
                    ScopePath = grant.Scope.Path,
                    ExpiresAt = grant.ExpiresAt,
                    ApprovalMode = grant.ApprovalMode.ToString(),
                    PolicyVersion = agent.PolicyVersion,
                    Revoked = grant.Revoked,
                    RegisteredAt = agent.CreatedAt,
                }));
                _context.Budgets.AddRange(agent.Budgets.Select(budget => new AgentBudgetAllocationRow
                {
                    OwnerUserId = agent.OwnerUserId,
                    AgentId = agent.AgentId,
                    Category = budget.Category.ToString(),
                    LimitUnits = budget.LimitUnits,
                }));
                await _context.SaveChangesAsync(cancellationToken);
                return true;
            });

        public Task<bool> TryUpdateAgentAsync(
            AgentSnapshot updated,
            long expectedVersion,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                int affected = await _context.Agents
                    .Where(row => row.OwnerUserId == updated.OwnerUserId
                        && row.AgentId == updated.AgentId
                        && row.Version == expectedVersion)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(row => row.Status, updated.Status.ToString())
                            .SetProperty(row => row.ModelProvider, updated.Model.Provider)
                            .SetProperty(row => row.ModelId, updated.Model.Model)
                            .SetProperty(row => row.SecretKeyName, updated.Model.SecretKeyName)
                            .SetProperty(row => row.Version, updated.Version)
                            .SetProperty(row => row.UpdatedAt, updated.UpdatedAt),
                        cancellationToken);
                return affected == 1;
            });

        public Task MarkGrantsRevokedAsync(
            string ownerUserId,
            Guid agentId,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                await _context.Grants
                    .Where(grant => grant.OwnerUserId == ownerUserId && grant.AgentId == agentId)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(grant => grant.Revoked, true),
                        cancellationToken);
            });

        public Task<bool> TryInsertReceiptAsync(
            CommandReceipt receipt,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                int inserted = await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO sereinwhile.agent_command_receipt
                        (owner_user_id, agent_id, command_id, command_type, payload_hash,
                         result_version, recorded_at)
                    VALUES
                        ({receipt.OwnerUserId}, {receipt.AgentId}, {receipt.CommandId},
                         {receipt.CommandType}, {receipt.PayloadHash}, {receipt.ResultVersion},
                         {receipt.RecordedAt})
                    ON CONFLICT (owner_user_id, agent_id, command_id) DO NOTHING
                    """,
                    cancellationToken);
                return inserted == 1;
            });

        public Task AppendAuditAsync(AuditRecord audit, CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                _context.Audits.Add(new AgentAuditEventRow
                {
                    AuditId = audit.AuditId,
                    OwnerUserId = audit.OwnerUserId,
                    AgentId = audit.AgentId,
                    OccurredAt = audit.OccurredAt,
                    Action = audit.Action.ToString(),
                    Outcome = audit.Outcome.ToString(),
                    PolicyError = audit.PolicyError.ToString(),
                    Version = audit.Version,
                    Capability = audit.Capability,
                    Operation = audit.Operation,
                    GrantId = audit.GrantId,
                    RequestId = audit.RequestId,
                    AmountUnits = audit.AmountUnits,
                });
                await _context.SaveChangesAsync(cancellationToken);
            });

        public Task<IReadOnlyList<AuditRecord>> ReadAuditAsync(
            string ownerUserId,
            Guid agentId,
            CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                List<AgentAuditEventRow> rows = await _context.Audits
                    .AsNoTracking()
                    .Where(audit => audit.OwnerUserId == ownerUserId && audit.AgentId == agentId)
                    .OrderBy(audit => audit.OccurredAt)
                    .ThenBy(audit => audit.AuditId)
                    .ToListAsync(cancellationToken);
                return (IReadOnlyList<AuditRecord>)rows.Select(MapAudit).ToArray();
            });

        public Task CommitAsync(CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                await _transaction.CommitAsync(cancellationToken);
                _completed = true;
            });

        public Task RollbackAsync(CancellationToken cancellationToken = default) =>
            GuardAsync(async () =>
            {
                if (_completed)
                {
                    return;
                }

                await _transaction.RollbackAsync(cancellationToken);
                _completed = true;
            });

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_completed)
                {
                    await _transaction.RollbackAsync(CancellationToken.None);
                }
            }
            finally
            {
                await _transaction.DisposeAsync();
                await _context.DisposeAsync();
            }
        }

        private static async Task<T> GuardAsync<T>(Func<Task<T>> action)
        {
            try
            {
                return await action();
            }
            catch (DbUpdateException exception)
            {
                throw new AgentControlStoreException("The control-plane store rejected a write.", exception);
            }
            catch (DbException exception)
            {
                throw new AgentControlStoreException("The control-plane store failed.", exception);
            }
        }

        private static async Task GuardAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (DbUpdateException exception)
            {
                throw new AgentControlStoreException("The control-plane store rejected a write.", exception);
            }
            catch (DbException exception)
            {
                throw new AgentControlStoreException("The control-plane store failed.", exception);
            }
        }

        private static AgentSnapshot MapAgent(AgentInstanceRow row)
        {
            AgentStatus status = ParseStatus(row.Status);
            var grants = row.Grants
                .Select(MapGrant)
                .OrderBy(grant => grant.GrantId, StringComparer.Ordinal)
                .ToArray();
            var budgets = row.Budgets
                .Select(MapBudget)
                .OrderBy(budget => budget.Category)
                .ToArray();
            return new AgentSnapshot(
                row.OwnerUserId,
                row.AgentId,
                row.Name,
                status,
                row.Version,
                row.PolicyVersion,
                new AgentModelConfiguration(row.ModelProvider, row.ModelId, row.SecretKeyName),
                row.CreatedAt,
                row.UpdatedAt,
                grants,
                budgets);
        }

        private static AgentStatus ParseStatus(string value) =>
            Enum.TryParse(value, ignoreCase: false, out AgentStatus status) && Enum.IsDefined(status)
                ? status
                : throw new AgentControlStoreException("A persisted Agent status is invalid.");

        private static GrantDefinition MapGrant(AgentGrantRow row)
        {
            if (!Enum.TryParse(row.ApprovalMode, ignoreCase: false, out ApprovalMode approvalMode)
                || !Enum.IsDefined(approvalMode))
            {
                throw new AgentControlStoreException("A persisted grant approval mode is invalid.");
            }

            return new GrantDefinition(
                row.GrantId,
                row.Capability,
                row.Operation,
                row.Purpose,
                MapScope(row),
                row.ExpiresAt,
                approvalMode,
                row.Revoked);
        }

        private static ResourceScope MapScope(AgentGrantRow row)
        {
            switch (row.ScopeKind)
            {
                case "global" when row.ScopeId is null && row.ScopePath is null:
                    return ResourceScope.Global;
                case "scope" when ResourceScope.TryForScope(row.ScopeId, out ResourceScope? scope):
                    return scope!;
                case "exact" when ResourceScope.TryExact(row.ScopeId, row.ScopePath, out ResourceScope? exact):
                    return exact!;
                case "prefix" when ResourceScope.TryPrefix(row.ScopeId, row.ScopePath, out ResourceScope? prefix):
                    return prefix!;
                default:
                    throw new AgentControlStoreException("A persisted grant scope is invalid.");
            }
        }

        private static BudgetAllocationDefinition MapBudget(AgentBudgetAllocationRow row) =>
            Enum.TryParse(row.Category, ignoreCase: false, out BudgetCategory category)
                && Enum.IsDefined(category)
                ? new BudgetAllocationDefinition(category, row.LimitUnits)
                : throw new AgentControlStoreException("A persisted budget category is invalid.");

        private static AuditRecord MapAudit(AgentAuditEventRow row)
        {
            if (!Enum.TryParse(row.Action, ignoreCase: false, out AgentControlAction action)
                || !Enum.IsDefined(action)
                || !Enum.TryParse(row.Outcome, ignoreCase: false, out AgentControlError outcome)
                || !Enum.IsDefined(outcome)
                || !Enum.TryParse(row.PolicyError, ignoreCase: false, out PolicyErrorCode policyError)
                || !Enum.IsDefined(policyError))
            {
                throw new AgentControlStoreException("A persisted audit record is invalid.");
            }

            return new AuditRecord(
                row.AuditId,
                row.OwnerUserId,
                row.AgentId,
                row.OccurredAt,
                action,
                outcome,
                policyError,
                row.Version,
                row.Capability,
                row.Operation,
                row.GrantId,
                row.RequestId,
                row.AmountUnits);
        }

        private static string ScopeKindText(ResourceScopeKind kind) => kind switch
        {
            ResourceScopeKind.Global => "global",
            ResourceScopeKind.Scope => "scope",
            ResourceScopeKind.Exact => "exact",
            ResourceScopeKind.Prefix => "prefix",
            _ => throw new AgentControlStoreException("An unsupported resource scope kind was supplied."),
        };
    }
}
