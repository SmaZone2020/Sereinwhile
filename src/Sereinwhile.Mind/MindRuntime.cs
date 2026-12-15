using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.Mind;

/// <summary>
/// In-memory mind state, journal and prompt studio. State updates are
/// optimistic and versioned; journals are scope-isolated and redactable;
/// prompt edits create new versions, review is explicit and rollback creates a
/// new active version rather than rewriting history. No model call is made.
/// </summary>
public sealed class MindRuntime
{
    private readonly object _gate = new();
    private readonly Dictionary<MindScope, List<MindSnapshot>> _states = [];
    private readonly Dictionary<MindScope, List<JournalEntry>> _journal = [];
    private readonly Dictionary<MindScope, Dictionary<string, List<PromptVersion>>> _prompts = [];

    public MindResult CreateState(MindScope scope, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        if (!ValidateScope(scope) || !ValidateValues(values) || now == default)
        {
            return Error(MindError.InvalidRequest, "invalid state");
        }

        lock (_gate)
        {
            if (_states.ContainsKey(scope))
            {
                return Error(MindError.Conflict, "state already exists");
            }

            var snapshot = new MindSnapshot(scope, new Dictionary<string, string>(values), 1, now);
            _states.Add(scope, [snapshot]);
            return new MindResult(MindError.None, Snapshot: snapshot, Detail: "created");
        }
    }

    public MindResult UpdateState(
        MindScope scope,
        IReadOnlyDictionary<string, string> values,
        long expectedVersion,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope) || !ValidateValues(values) || now == default || expectedVersion <= 0)
        {
            return Error(MindError.InvalidRequest, "invalid state update");
        }

        lock (_gate)
        {
            if (!_states.TryGetValue(scope, out List<MindSnapshot>? history) || history.Count == 0)
            {
                return Error(MindError.NotFound, "state not found");
            }

            MindSnapshot current = history[^1];
            if (current.Version != expectedVersion)
            {
                return Error(MindError.Conflict, "state version conflict");
            }

            var next = new MindSnapshot(scope, new Dictionary<string, string>(values), current.Version + 1, now);
            history.Add(next);
            return new MindResult(MindError.None, Snapshot: next, Detail: "updated");
        }
    }

    public MindResult RollbackState(MindScope scope, long targetVersion, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(scope, out List<MindSnapshot>? history) || history.Count == 0)
            {
                return Error(MindError.NotFound, "state not found");
            }

            MindSnapshot? target = history.FirstOrDefault(snapshot => snapshot.Version == targetVersion);
            if (target is null)
            {
                return Error(MindError.NotFound, "target state version not found");
            }

            MindSnapshot current = history[^1];
            var rollback = new MindSnapshot(
                scope,
                new Dictionary<string, string>(target.Values),
                current.Version + 1,
                now);
            history.Add(rollback);
            return new MindResult(MindError.None, Snapshot: rollback, Detail: "rolled back");
        }
    }

    public MindSnapshot? GetState(MindScope scope)
    {
        lock (_gate)
        {
            return _states.TryGetValue(scope, out List<MindSnapshot>? history) && history.Count > 0
                ? history[^1]
                : null;
        }
    }

    public MindResult AddJournal(
        MindScope scope,
        Guid entryId,
        string content,
        IReadOnlyList<string> tags,
        JournalVisibility visibility,
        DateTimeOffset now,
        string kind = "Note",
        string source = "owner",
        IReadOnlyList<string>? evidenceRefs = null)
    {
        string[] evidence = evidenceRefs?.ToArray() ?? Array.Empty<string>();
        if (!ValidateScope(scope)
            || entryId == Guid.Empty
            || string.IsNullOrWhiteSpace(content)
            || content.Length > 8_000
            || tags is null
            || tags.Count > 16
            || tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Length > 64)
            || !Enum.IsDefined(visibility)
            || now == default
            || !MindJournalRules.IsValidKind(kind)
            || !MindJournalRules.IsValidSource(source)
            || evidence.Length > 8
            || evidence.Any(reference => string.IsNullOrWhiteSpace(reference)
                || reference.Length > 256
                || reference.Any(char.IsControl)))
        {
            return Error(MindError.InvalidRequest, "invalid journal entry");
        }

        lock (_gate)
        {
            if (!_journal.TryGetValue(scope, out List<JournalEntry>? entries))
            {
                entries = [];
                _journal.Add(scope, entries);
            }

            if (entries.Any(entry => entry.EntryId == entryId))
            {
                return Error(MindError.Conflict, "journal entry id exists");
            }

            var entry = new JournalEntry(
                entryId,
                scope,
                content,
                tags.ToArray(),
                visibility,
                now,
                kind,
                source,
                evidence);
            entries.Add(entry);
            return new MindResult(MindError.None, Journal: entry, Detail: "stored");
        }
    }

    public IReadOnlyList<JournalEntry> ListJournal(MindScope scope, JournalVisibility? visibility = null)
    {
        if (!ValidateScope(scope))
        {
            return Array.Empty<JournalEntry>();
        }

        lock (_gate)
        {
            return _journal.TryGetValue(scope, out List<JournalEntry>? entries)
                ? entries.Where(entry => visibility is null || entry.Visibility == visibility).ToArray()
                : Array.Empty<JournalEntry>();
        }
    }

    public static string RedactJournal(JournalEntry entry, IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string redacted = entry.Content;
        foreach (string secret in secrets.Where(value => !string.IsNullOrEmpty(value)))
        {
            redacted = redacted.Replace(secret, "[redacted]", StringComparison.Ordinal);
        }

        return redacted;
    }

    public MindResult CreatePrompt(
        MindScope scope,
        Guid promptId,
        string name,
        string content,
        string createdBy,
        DateTimeOffset now)
    {
        if (!ValidatePrompt(scope, promptId, name, content, createdBy, now))
        {
            return Error(MindError.InvalidRequest, "invalid prompt");
        }

        lock (_gate)
        {
            List<PromptVersion> versions = Versions(scope, name);
            int version = versions.Count + 1;
            var prompt = new PromptVersion(
                promptId,
                scope,
                name,
                version,
                content,
                HashContent(content),
                PromptStatus.Draft,
                createdBy,
                ReviewedBy: null,
                now);
            versions.Add(prompt);
            return new MindResult(MindError.None, Prompt: prompt, Detail: "draft created");
        }
    }

    public MindResult ReviewPrompt(MindScope scope, string name, int version, string reviewer, DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(reviewer)
            || reviewer.Length > 128
            || now == default)
        {
            return Error(MindError.InvalidRequest, "invalid prompt review");
        }

        lock (_gate)
        {
            PromptVersion? prompt = FindPrompt(scope, name, version);
            if (prompt is null)
            {
                return Error(MindError.NotFound, "prompt not found");
            }

            if (prompt.Status != PromptStatus.Draft)
            {
                return Error(MindError.InvalidState, "only a draft can be reviewed");
            }

            PromptVersion reviewed = prompt with
            {
                Status = PromptStatus.Reviewed,
                ReviewedBy = reviewer,
            };
            ReplacePrompt(scope, name, reviewed);
            return new MindResult(MindError.None, Prompt: reviewed, Detail: "reviewed");
        }
    }

    public MindResult ActivatePrompt(MindScope scope, string name, int version, DateTimeOffset now)
    {
        lock (_gate)
        {
            PromptVersion? prompt = FindPrompt(scope, name, version);
            if (prompt is null)
            {
                return Error(MindError.NotFound, "prompt not found");
            }

            if (prompt.Status != PromptStatus.Reviewed)
            {
                return Error(MindError.NotReviewed, "prompt is not reviewed");
            }

            SupersedeActive(scope, name);
            PromptVersion active = prompt with { Status = PromptStatus.Active };
            ReplacePrompt(scope, name, active);
            return new MindResult(MindError.None, Prompt: active, Detail: "activated");
        }
    }

    public MindResult RollbackPrompt(MindScope scope, string name, int targetVersion, string reviewer, DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(reviewer)
            || reviewer.Length > 128
            || now == default)
        {
            return Error(MindError.InvalidRequest, "invalid prompt rollback");
        }

        lock (_gate)
        {
            List<PromptVersion> versions = Versions(scope, name);
            if (versions.Count == 0)
            {
                return Error(MindError.NotFound, "prompt not found");
            }

            PromptVersion? target = versions.FirstOrDefault(prompt => prompt.Version == targetVersion);
            if (target is null)
            {
                return Error(MindError.NotFound, "target prompt version not found");
            }

            SupersedeActive(scope, name);
            var rollback = new PromptVersion(
                target.PromptId,
                scope,
                name,
                versions.Max(prompt => prompt.Version) + 1,
                target.Content,
                target.ContentHash,
                PromptStatus.Active,
                reviewer,
                reviewer,
                now);
            versions.Add(rollback);
            return new MindResult(MindError.None, Prompt: rollback, Detail: "rolled back as a new active version");
        }
    }

    public IReadOnlyList<PromptVersion> ListPrompts(MindScope scope, string? name = null)
    {
        if (!ValidateScope(scope))
        {
            return Array.Empty<PromptVersion>();
        }

        lock (_gate)
        {
            if (!_prompts.TryGetValue(scope, out Dictionary<string, List<PromptVersion>>? prompts))
            {
                return Array.Empty<PromptVersion>();
            }

            return prompts.Values
                .Where(versions => name is null || versions.Any(prompt => string.Equals(prompt.Name, name, StringComparison.Ordinal)))
                .SelectMany(versions => versions)
                .OrderBy(prompt => prompt.Name, StringComparer.Ordinal)
                .ThenBy(prompt => prompt.Version)
                .ToArray();
        }
    }

    public PromptDiff? Diff(MindScope scope, string name, int fromVersion, int toVersion)
    {
        PromptVersion? from = FindPrompt(scope, name, fromVersion);
        PromptVersion? to = FindPrompt(scope, name, toVersion);
        if (from is null || to is null)
        {
            return null;
        }

        string[] left = from.Content.Split('\n');
        string[] right = to.Content.Split('\n');
        var lines = new List<DiffLine>();
        int[,] matrix = new int[left.Length + 1, right.Length + 1];
        for (int i = left.Length - 1; i >= 0; i--)
        {
            for (int j = right.Length - 1; j >= 0; j--)
            {
                matrix[i, j] = left[i] == right[j]
                    ? matrix[i + 1, j + 1] + 1
                    : Math.Max(matrix[i + 1, j], matrix[i, j + 1]);
            }
        }

        int x = 0;
        int y = 0;
        while (x < left.Length && y < right.Length)
        {
            if (left[x] == right[y])
            {
                lines.Add(new DiffLine("same", left[x]));
                x++;
                y++;
            }
            else if (matrix[x + 1, y] >= matrix[x, y + 1])
            {
                lines.Add(new DiffLine("remove", left[x]));
                x++;
            }
            else
            {
                lines.Add(new DiffLine("add", right[y]));
                y++;
            }
        }

        while (x < left.Length)
        {
            lines.Add(new DiffLine("remove", left[x++]));
        }

        while (y < right.Length)
        {
            lines.Add(new DiffLine("add", right[y++]));
        }

        return new PromptDiff(name, fromVersion, toVersion, lines);
    }

    private List<PromptVersion> Versions(MindScope scope, string name)
    {
        if (!_prompts.TryGetValue(scope, out Dictionary<string, List<PromptVersion>>? prompts))
        {
            prompts = new Dictionary<string, List<PromptVersion>>(StringComparer.Ordinal);
            _prompts.Add(scope, prompts);
        }

        if (!prompts.TryGetValue(name, out List<PromptVersion>? versions))
        {
            versions = [];
            prompts.Add(name, versions);
        }

        return versions;
    }

    private PromptVersion? FindPrompt(MindScope scope, string name, int version)
    {
        if (!_prompts.TryGetValue(scope, out Dictionary<string, List<PromptVersion>>? prompts)
            || !prompts.TryGetValue(name, out List<PromptVersion>? versions))
        {
            return null;
        }

        return versions.FirstOrDefault(prompt => prompt.Version == version);
    }

    private void ReplacePrompt(MindScope scope, string name, PromptVersion prompt)
    {
        List<PromptVersion> versions = Versions(scope, name);
        int index = versions.FindIndex(existing => existing.Version == prompt.Version);
        if (index >= 0)
        {
            versions[index] = prompt;
        }
    }

    private void SupersedeActive(MindScope scope, string name)
    {
        List<PromptVersion> versions = Versions(scope, name);
        for (int index = 0; index < versions.Count; index++)
        {
            if (versions[index].Status == PromptStatus.Active)
            {
                versions[index] = versions[index] with { Status = PromptStatus.Superseded };
            }
        }
    }

    private static bool ValidatePrompt(
        MindScope scope,
        Guid promptId,
        string name,
        string content,
        string createdBy,
        DateTimeOffset now) =>
        ValidateScope(scope)
        && promptId != Guid.Empty
        && !string.IsNullOrWhiteSpace(name)
        && name.Length <= 128
        && !string.IsNullOrWhiteSpace(content)
        && content.Length <= 8_000
        && !string.IsNullOrWhiteSpace(createdBy)
        && createdBy.Length <= 128
        && now != default;

    private static bool ValidateValues(IReadOnlyDictionary<string, string> values) =>
        values is not null
        && values.Count <= 32
        && values.All(pair =>
            !string.IsNullOrWhiteSpace(pair.Key)
            && pair.Key.Length <= 128
            && !string.IsNullOrWhiteSpace(pair.Value)
            && pair.Value.Length <= 4_096);

    private static bool ValidateScope(MindScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty;

    private static string HashContent(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static MindResult Error(MindError error, string detail) =>
        new(error, Detail: detail);
}
