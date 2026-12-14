namespace Sereinwhile.Schema;

/// <summary>
/// One ordered, tracked forward migration. <see cref="LoadSqlAsync"/> returns the
/// embedded idempotent script; the runner hashes its normalized text.
/// </summary>
public sealed record SchemaMigrationDefinition(
    int Version,
    string Name,
    Func<CancellationToken, Task<string>> LoadSqlAsync);

public sealed record SchemaMigrationResult(
    int Total,
    int Applied,
    IReadOnlyList<string> AppliedNames);

public sealed class SchemaMigrationException : Exception
{
    public SchemaMigrationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
