namespace Sereinwhile.WorldModel;

/// <summary>
/// In-memory temporal world model. Claims are scoped by owner/Agent/project,
/// carry validity intervals and provenance, detect overlapping contradictions,
/// support supersession and recursive deletion, and can be derived from file
/// events. It is not durable.
/// </summary>
public sealed class WorldStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, WorldClaim> _claims = [];

    public WorldResult Remember(WorldClaim claim, DateTimeOffset now)
    {
        if (!ValidateClaim(claim) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid claim");
        }

        lock (_gate)
        {
            if (_claims.ContainsKey(claim.ClaimId))
            {
                return new WorldResult(WorldError.Duplicate, _claims[claim.ClaimId], null, "claim id already exists");
            }

            WorldClaim? conflict = _claims.Values.FirstOrDefault(existing =>
                existing.Status == ClaimStatus.Active
                && existing.Scope == claim.Scope
                && string.Equals(existing.Subject, claim.Subject, StringComparison.Ordinal)
                && string.Equals(existing.Predicate, claim.Predicate, StringComparison.Ordinal)
                && Overlaps(existing, claim)
                && !string.Equals(existing.Value, claim.Value, StringComparison.Ordinal));
            if (conflict is not null)
            {
                return new WorldResult(WorldError.Conflict, null, conflict, "overlapping different value");
            }

            WorldClaim? duplicate = _claims.Values.FirstOrDefault(existing =>
                existing.Status == ClaimStatus.Active
                && existing.Scope == claim.Scope
                && string.Equals(existing.Subject, claim.Subject, StringComparison.Ordinal)
                && string.Equals(existing.Predicate, claim.Predicate, StringComparison.Ordinal)
                && Overlaps(existing, claim)
                && string.Equals(existing.Value, claim.Value, StringComparison.Ordinal));
            if (duplicate is not null)
            {
                return new WorldResult(WorldError.Duplicate, duplicate, null, "overlapping identical value");
            }

            if (claim.DerivedFrom.Any(id =>
                !_claims.TryGetValue(id, out WorldClaim? parent)
                || parent.Scope != claim.Scope
                || parent.Status == ClaimStatus.Deleted))
            {
                return Error(WorldError.InvalidRequest, "derived-from parent is missing, out of scope or deleted");
            }

            WorldClaim stored = claim with
            {
                Status = ClaimStatus.Active,
                Version = Math.Max(1, claim.Version),
                CreatedAt = claim.CreatedAt == default ? now : claim.CreatedAt,
            };
            _claims.Add(stored.ClaimId, stored);
            return new WorldResult(WorldError.None, stored, null, "stored");
        }
    }

    public WorldResult IngestFileEvent(WorldFileEvent fileEvent, DateTimeOffset now)
    {
        if (!ValidateFileEvent(fileEvent) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid file event");
        }

        var claim = new WorldClaim(
            fileEvent.EventId,
            fileEvent.Scope,
            fileEvent.RelativePath,
            "file.event",
            fileEvent.Kind,
            fileEvent.ObservedAt,
            fileEvent.ValidUntil,
            new WorldSource("file", fileEvent.RelativePath, fileEvent.ContentHash, fileEvent.ObservedAt),
            ClaimStatus.Active,
            Array.Empty<Guid>(),
            Version: 1,
            CreatedAt: now);
        return Remember(claim, now);
    }

    public IReadOnlyList<WorldClaim> Recall(
        WorldScope scope,
        DateTimeOffset at,
        string? subject = null,
        string? predicate = null)
    {
        if (!ValidateScope(scope)
            || at == default
            || (subject is not null && (subject.Length == 0 || subject.Length > 512))
            || (predicate is not null && (predicate.Length == 0 || predicate.Length > 128)))
        {
            return Array.Empty<WorldClaim>();
        }

        lock (_gate)
        {
            return _claims.Values
                .Where(claim => claim.Scope == scope)
                .Where(claim => claim.Status == ClaimStatus.Active)
                .Where(claim => claim.ValidFrom <= at)
                .Where(claim => claim.ValidUntil is null || at < claim.ValidUntil)
                .Where(claim => subject is null || string.Equals(claim.Subject, subject, StringComparison.Ordinal))
                .Where(claim => predicate is null || string.Equals(claim.Predicate, predicate, StringComparison.Ordinal))
                .OrderBy(claim => claim.ValidFrom)
                .ThenBy(claim => claim.ClaimId)
                .ToArray();
        }
    }

    public WorldResult Supersede(Guid claimId, WorldScope scope, DateTimeOffset now)
    {
        if (claimId == Guid.Empty || !ValidateScope(scope) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid supersede request");
        }

        lock (_gate)
        {
            if (!_claims.TryGetValue(claimId, out WorldClaim? claim) || claim.Scope != scope)
            {
                return Error(WorldError.NotFound, "claim not found");
            }

            if (claim.Status == ClaimStatus.Deleted)
            {
                return Error(WorldError.NotFound, "claim is deleted");
            }

            if (now <= claim.ValidFrom)
            {
                return Error(WorldError.InvalidRequest, "supersede time is not after the claim start");
            }

            WorldClaim superseded = claim with
            {
                Status = ClaimStatus.Superseded,
                ValidUntil = claim.ValidUntil is null || claim.ValidUntil > now ? now : claim.ValidUntil,
                Version = claim.Version + 1,
            };
            _claims[claimId] = superseded;
            return new WorldResult(WorldError.None, superseded, null, "superseded");
        }
    }

    public WorldResult Delete(Guid claimId, WorldScope scope, DateTimeOffset now)
    {
        if (claimId == Guid.Empty || !ValidateScope(scope) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid delete request");
        }

        lock (_gate)
        {
            if (!_claims.TryGetValue(claimId, out WorldClaim? root) || root.Scope != scope)
            {
                return Error(WorldError.NotFound, "claim not found");
            }

            HashSet<Guid> deleted = [claimId];
            int affected = DeleteOne(root, now, deleted);
            bool changed;
            do
            {
                changed = false;
                foreach (WorldClaim claim in _claims.Values.ToArray())
                {
                    if (!claim.DerivedFrom.Any(deleted.Contains))
                    {
                        continue;
                    }

                    if (claim.Status == ClaimStatus.Deleted)
                    {
                        if (deleted.Add(claim.ClaimId))
                        {
                            changed = true;
                        }

                        continue;
                    }

                    affected += DeleteOne(claim, now, deleted);
                    changed = true;
                }
            }
            while (changed);

            return new WorldResult(WorldError.None, _claims[claimId], null, $"deleted {affected}", Affected: affected);
        }
    }

    public WorldClaim? Get(Guid claimId, WorldScope scope)
    {
        lock (_gate)
        {
            return _claims.TryGetValue(claimId, out WorldClaim? claim) && claim.Scope == scope ? claim : null;
        }
    }

    public WorldClaim? Read(Guid claimId, WorldScope scope) => Get(claimId, scope);

    private int DeleteOne(WorldClaim claim, DateTimeOffset now, HashSet<Guid> deleted)
    {
        if (claim.Status == ClaimStatus.Deleted)
        {
            return 0;
        }

        _claims[claim.ClaimId] = claim with { Status = ClaimStatus.Deleted, Version = claim.Version + 1 };
        deleted.Add(claim.ClaimId);
        return 1;
    }

    private static bool Overlaps(WorldClaim existing, WorldClaim candidate) =>
        (existing.ValidUntil is null || existing.ValidUntil > candidate.ValidFrom)
        && (candidate.ValidUntil is null || candidate.ValidUntil > existing.ValidFrom);

    private static WorldClaim? Find(Guid id) => null;

    private static WorldResult Error(WorldError error, string detail) =>
        new(error, null, null, detail);

    private static bool ValidateClaim(WorldClaim claim) =>
        claim is not null
        && claim.ClaimId != Guid.Empty
        && ValidateScope(claim.Scope)
        && !string.IsNullOrWhiteSpace(claim.Subject)
        && claim.Subject.Length <= 512
        && !string.IsNullOrWhiteSpace(claim.Predicate)
        && claim.Predicate.Length <= 128
        && !string.IsNullOrWhiteSpace(claim.Value)
        && claim.Value.Length <= 4_096
        && claim.ValidFrom != default
        && (claim.ValidUntil is null || claim.ValidUntil > claim.ValidFrom)
        && claim.Source is not null
        && !string.IsNullOrWhiteSpace(claim.Source.Kind)
        && claim.Source.Kind.Length <= 128
        && !string.IsNullOrWhiteSpace(claim.Source.Reference)
        && claim.Source.Reference.Length <= 512
        && claim.Source.ObservedAt != default
        && claim.DerivedFrom is not null
        && claim.DerivedFrom.Count <= 32
        && claim.DerivedFrom.Distinct().Count() == claim.DerivedFrom.Count
        && claim.DerivedFrom.All(id => id != Guid.Empty && id != claim.ClaimId);

    private static bool ValidateFileEvent(WorldFileEvent fileEvent) =>
        fileEvent is not null
        && fileEvent.EventId != Guid.Empty
        && ValidateScope(fileEvent.Scope)
        && IsSafeRelativePath(fileEvent.RelativePath)
        && !string.IsNullOrWhiteSpace(fileEvent.Kind)
        && fileEvent.Kind.Length <= 128
        && fileEvent.ContentHash is { Length: >= 32 and <= 128 }
        && fileEvent.ContentHash.All(char.IsAsciiHexDigit)
        && fileEvent.ObservedAt != default
        && (fileEvent.ValidUntil is null || fileEvent.ValidUntil > fileEvent.ObservedAt);

    private static bool ValidateScope(WorldScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(scope.ProjectId)
        && scope.ProjectId.Length <= 128;

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512)
        {
            return false;
        }

        string replaced = path.Replace('\\', '/');
        if (replaced.StartsWith('/') || replaced.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        return replaced.Split('/').All(segment =>
            segment.Length > 0
            && segment is not ("." or "..")
            && !segment.EndsWith(' ')
            && !segment.EndsWith('.'));
    }
}
