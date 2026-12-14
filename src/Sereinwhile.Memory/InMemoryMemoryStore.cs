namespace Sereinwhile.Memory;

/// <summary>
/// Deterministic in-memory memory store. It checks source/time/conflict,
/// supports temporary exclusion and recursively propagates deletion to facts
/// that declare the deleted fact as their source. It is not durable.
/// </summary>
public sealed class InMemoryMemoryStore : IMemoryStore
{
    private readonly object _gate = new();
    private readonly Dictionary<OwnerKey, Dictionary<Guid, MemoryFact>> _facts = [];

    public ValueTask<MemoryWriteResult> RememberAsync(
        MemoryCandidate candidate,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidateCandidate(candidate))
        {
            return ValueTask.FromResult(new MemoryWriteResult(MemoryError.InvalidRequest, null, null));
        }

        lock (_gate)
        {
            Dictionary<Guid, MemoryFact> facts = GetFacts(candidate.OwnerUserId, candidate.AgentId);
            if (facts.ContainsKey(candidate.MemoryId))
            {
                return ValueTask.FromResult(new MemoryWriteResult(
                    MemoryError.Duplicate,
                    facts[candidate.MemoryId],
                    null));
            }

            foreach (MemoryFact existing in facts.Values)
            {
                if (existing.Status != MemoryStatus.Active
                    || !string.Equals(existing.Subject, candidate.Subject, StringComparison.Ordinal)
                    || !string.Equals(existing.Predicate, candidate.Predicate, StringComparison.Ordinal)
                    || !Overlaps(existing, candidate))
                {
                    continue;
                }

                if (string.Equals(existing.Value, candidate.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                return ValueTask.FromResult(new MemoryWriteResult(MemoryError.Conflict, null, existing));
            }

            var fact = new MemoryFact(
                candidate.MemoryId,
                candidate.OwnerUserId,
                candidate.AgentId,
                candidate.Subject,
                candidate.Predicate,
                candidate.Value,
                candidate.ValidFrom,
                candidate.ValidUntil,
                candidate.Source,
                MemoryStatus.Active,
                ExcludedUntil: null,
                Version: 1,
                CreatedAt: now,
                UpdatedAt: now,
                candidate.DerivedFrom ?? Array.Empty<Guid>());
            facts.Add(fact.MemoryId, fact);
            return ValueTask.FromResult(new MemoryWriteResult(MemoryError.None, fact, null));
        }
    }

    public ValueTask<IReadOnlyList<MemoryFact>> RecallAsync(
        string ownerUserId,
        Guid agentId,
        DateTimeOffset at,
        string? subject,
        string? predicate,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || at == default
            || (subject is not null && !IsBoundedText(subject, 256))
            || (predicate is not null && !IsBoundedText(predicate, 256)))
        {
            return ValueTask.FromResult<IReadOnlyList<MemoryFact>>(Array.Empty<MemoryFact>());
        }

        lock (_gate)
        {
            if (!_facts.TryGetValue(new OwnerKey(ownerUserId, agentId), out Dictionary<Guid, MemoryFact>? facts))
            {
                return ValueTask.FromResult<IReadOnlyList<MemoryFact>>(Array.Empty<MemoryFact>());
            }

            MemoryFact[] selected = facts.Values
                .Where(fact => fact.Status == MemoryStatus.Active)
                .Where(fact => fact.ValidFrom <= at)
                .Where(fact => fact.ValidUntil is null || at < fact.ValidUntil)
                .Where(fact => fact.ExcludedUntil is null || fact.ExcludedUntil <= at)
                .Where(fact => subject is null || string.Equals(fact.Subject, subject, StringComparison.Ordinal))
                .Where(fact => predicate is null || string.Equals(fact.Predicate, predicate, StringComparison.Ordinal))
                .OrderBy(fact => fact.ValidFrom)
                .ThenBy(fact => fact.MemoryId)
                .ToArray();
            return ValueTask.FromResult<IReadOnlyList<MemoryFact>>(selected);
        }
    }

    public ValueTask<MemoryActionResult> ExcludeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset until,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || memoryId == Guid.Empty
            || now == default
            || until <= now)
        {
            return ValueTask.FromResult(new MemoryActionResult(MemoryError.InvalidRequest));
        }

        lock (_gate)
        {
            if (!TryGetFact(ownerUserId, agentId, memoryId, out MemoryFact? fact) || fact is null)
            {
                return ValueTask.FromResult(new MemoryActionResult(MemoryError.NotFound));
            }

            if (fact.Status == MemoryStatus.Deleted)
            {
                return ValueTask.FromResult(new MemoryActionResult(MemoryError.NotFound));
            }

            Dictionary<Guid, MemoryFact> facts = GetFacts(ownerUserId, agentId);
            facts[memoryId] = fact with
            {
                ExcludedUntil = until,
                Version = fact.Version + 1,
                UpdatedAt = now,
            };
            return ValueTask.FromResult(new MemoryActionResult(MemoryError.None, 1));
        }
    }

    public ValueTask<MemoryActionResult> DeleteAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty || now == default)
        {
            return ValueTask.FromResult(new MemoryActionResult(MemoryError.InvalidRequest));
        }

        lock (_gate)
        {
            if (!TryGetFact(ownerUserId, agentId, memoryId, out MemoryFact? root) || root is null)
            {
                return ValueTask.FromResult(new MemoryActionResult(MemoryError.NotFound));
            }

            Dictionary<Guid, MemoryFact> facts = GetFacts(ownerUserId, agentId);
            var deleted = new HashSet<Guid> { memoryId };
            int affected = DeleteOne(facts, root, now, deleted);
            bool changed;
            do
            {
                changed = false;
                foreach (MemoryFact fact in facts.Values.ToArray())
                {
                    if (fact.Status == MemoryStatus.Deleted
                        || !fact.DerivedFrom.Any(deleted.Contains))
                    {
                        continue;
                    }

                    affected += DeleteOne(facts, fact, now, deleted);
                    changed = true;
                }
            }
            while (changed);

            return ValueTask.FromResult(new MemoryActionResult(MemoryError.None, affected));
        }
    }

    public ValueTask<MemoryActionResult> SupersedeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty || now == default)
        {
            return ValueTask.FromResult(new MemoryActionResult(MemoryError.InvalidRequest));
        }

        lock (_gate)
        {
            if (!TryGetFact(ownerUserId, agentId, memoryId, out MemoryFact? fact) || fact is null)
            {
                return ValueTask.FromResult(new MemoryActionResult(MemoryError.NotFound));
            }

            if (fact.Status == MemoryStatus.Deleted)
            {
                return ValueTask.FromResult(new MemoryActionResult(MemoryError.NotFound));
            }

            Dictionary<Guid, MemoryFact> facts = GetFacts(ownerUserId, agentId);
            facts[memoryId] = fact with
            {
                Status = MemoryStatus.Superseded,
                ValidUntil = fact.ValidUntil is null || fact.ValidUntil > now ? now : fact.ValidUntil,
                ExcludedUntil = null,
                Version = fact.Version + 1,
                UpdatedAt = now,
            };
            return ValueTask.FromResult(new MemoryActionResult(MemoryError.None, 1));
        }
    }

    public ValueTask<MemoryFact?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty)
        {
            return ValueTask.FromResult<MemoryFact?>(null);
        }

        lock (_gate)
        {
            return ValueTask.FromResult(
                TryGetFact(ownerUserId, agentId, memoryId, out MemoryFact? fact) ? fact : null);
        }
    }

    public ValueTask<IReadOnlyList<MemoryFact>> ListAllAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return ValueTask.FromResult<IReadOnlyList<MemoryFact>>(Array.Empty<MemoryFact>());
        }

        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<MemoryFact>>(
                _facts.TryGetValue(new OwnerKey(ownerUserId, agentId), out Dictionary<Guid, MemoryFact>? facts)
                    ? facts.Values.OrderBy(fact => fact.MemoryId).ToArray()
                    : Array.Empty<MemoryFact>());
        }
    }

    private Dictionary<Guid, MemoryFact> GetFacts(string ownerUserId, Guid agentId)
    {
        var key = new OwnerKey(ownerUserId, agentId);
        if (_facts.TryGetValue(key, out Dictionary<Guid, MemoryFact>? facts))
        {
            return facts;
        }

        var created = new Dictionary<Guid, MemoryFact>();
        _facts.Add(key, created);
        return created;
    }

    private bool TryGetFact(string ownerUserId, Guid agentId, Guid memoryId, out MemoryFact? fact)
    {
        if (_facts.TryGetValue(new OwnerKey(ownerUserId, agentId), out Dictionary<Guid, MemoryFact>? facts)
            && facts.TryGetValue(memoryId, out MemoryFact? found))
        {
            fact = found;
            return true;
        }

        fact = null;
        return false;
    }

    private static int DeleteOne(
        Dictionary<Guid, MemoryFact> facts,
        MemoryFact fact,
        DateTimeOffset now,
        HashSet<Guid> deleted)
    {
        if (fact.Status == MemoryStatus.Deleted)
        {
            return 0;
        }

        facts[fact.MemoryId] = fact with
        {
            Status = MemoryStatus.Deleted,
            ExcludedUntil = null,
            Version = fact.Version + 1,
            UpdatedAt = now,
        };
        deleted.Add(fact.MemoryId);
        return 1;
    }

    private static bool ValidateCandidate(MemoryCandidate candidate)
    {
        if (candidate is null
            || candidate.MemoryId == Guid.Empty
            || !IsIdentifier(candidate.OwnerUserId)
            || candidate.AgentId == Guid.Empty
            || !IsBoundedText(candidate.Subject, 256)
            || !IsBoundedText(candidate.Predicate, 256)
            || !IsBoundedText(candidate.Value, 4_096)
            || candidate.ValidFrom == default
            || (candidate.ValidUntil is not null && candidate.ValidUntil <= candidate.ValidFrom)
            || candidate.Source is null
            || !IsBoundedText(candidate.Source.SourceId, 128)
            || !IsBoundedText(candidate.Source.Kind, 128)
            || !IsBoundedText(candidate.Source.Reference, 512)
            || candidate.Source.ObservedAt == default
            || !double.IsFinite(candidate.Source.Confidence)
            || candidate.Source.Confidence < 0
            || candidate.Source.Confidence > 1
            || candidate.DerivedFrom is not null && candidate.DerivedFrom.Count > 32)
        {
            return false;
        }

        return candidate.DerivedFrom is null
            || candidate.DerivedFrom.All(id => id != Guid.Empty)
            && candidate.DerivedFrom.Distinct().Count() == candidate.DerivedFrom.Count;
    }

    private static bool Overlaps(MemoryFact existing, MemoryCandidate candidate) =>
        (existing.ValidUntil is null || existing.ValidUntil > candidate.ValidFrom)
        && (candidate.ValidUntil is null || candidate.ValidUntil > existing.ValidFrom);

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static bool IsBoundedText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private readonly record struct OwnerKey(string OwnerUserId, Guid AgentId);
}
