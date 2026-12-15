using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Sereinwhile.Workspace;

namespace Sereinwhile.Host;

public sealed record WorkspaceListEntryDto(
    string Name,
    string RelativePath,
    string Kind,
    long? SizeBytes);

public sealed record WorkspaceListResultDto(
    string WorkspaceId,
    string RelativePath,
    bool Truncated,
    IReadOnlyList<WorkspaceListEntryDto> Entries);

public sealed record WorkspaceStatResultDto(
    string WorkspaceId,
    string RelativePath,
    string Kind,
    long? SizeBytes,
    string? Sha256);

public sealed record WorkspaceReadResultDto(
    string WorkspaceId,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    string Content);

public sealed record WorkspaceWriteResultDto(
    string WorkspaceId,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    bool Created);

public sealed record WorkspaceExecuteResultDto(
    string WorkspaceId,
    string Command,
    string RelativePath,
    int? ExitCode,
    string Stdout,
    string Stderr,
    bool TimedOut,
    bool OutputTruncated);

public sealed record WorkspaceFileError(string Code, string Message, int StatusCode);

public sealed record WorkspaceFileOutcome<T>(T? Value, WorkspaceFileError? Error)
    where T : class;

/// <summary>
/// Filesystem operations with real trusted-path rechecks. Every path segment from
/// the registered root to the target is checked for symlink/junction/reparse
/// points immediately before access; relative paths are normalized by
/// WorkspaceRuntime and revalidated under the root. Writes are UTF-8 text only,
/// bounded and atomic via a temp file in the same directory.
/// </summary>
public static class WorkspaceFileSystem
{
    public const int MaximumTextBytes = 65_536;
    public const int MaximumListEntries = 200;
    private const int MaximumEnumeratedEntries = 500;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool IsSecretPath(string normalizedRelativePath) =>
        normalizedRelativePath.Split('/').Any(IsSecretSegment);

    public static bool IsSecretSegment(string segment)
    {
        string lower = segment.ToLowerInvariant();
        return lower is ".env" or ".git" or ".ssh" or "id_rsa" or "id_dsa" or "id_ecdsa" or "id_ed25519"
            || lower.StartsWith(".env.", StringComparison.Ordinal)
            || lower.EndsWith(".pem", StringComparison.Ordinal)
            || lower.EndsWith(".key", StringComparison.Ordinal)
            || lower.EndsWith(".pfx", StringComparison.Ordinal)
            || lower.EndsWith(".p12", StringComparison.Ordinal)
            || lower.EndsWith(".kdbx", StringComparison.Ordinal);
    }

    public static bool TryResolveRoot(string rootPath, out string rootFull, out WorkspaceFileError? error)
    {
        rootFull = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(rootPath)
            || rootPath.Length > 1_024
            || rootPath.Any(char.IsControl)
            || !Path.IsPathFullyQualified(rootPath))
        {
            error = new WorkspaceFileError("DeniedInvalid", "The workspace root path is invalid.", 403);
            return false;
        }

        try
        {
            rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = new WorkspaceFileError("DeniedInvalid", "The workspace root path is invalid.", 403);
            return false;
        }

        string? pathRoot = Path.GetPathRoot(rootFull);
        if (string.IsNullOrEmpty(pathRoot)
            || string.Equals(
                Path.TrimEndingDirectorySeparator(pathRoot),
                rootFull,
                PathComparison))
        {
            error = new WorkspaceFileError("DeniedInvalid", "The filesystem root cannot be registered as a workspace.", 400);
            return false;
        }

        if (!Directory.Exists(rootFull))
        {
            error = new WorkspaceFileError("DeniedState", "The workspace root is unavailable.", 403);
            return false;
        }

        if (IsReparsePoint(rootFull))
        {
            error = new WorkspaceFileError("DeniedEscape", "The workspace root is a link or reparse point.", 403);
            return false;
        }

        return true;
    }

    public static WorkspaceFileOutcome<WorkspaceListResultDto> List(
        string workspaceId,
        string rootPath,
        string normalizedRelativePath)
    {
        if (!TryResolveRoot(rootPath, out string rootFull, out WorkspaceFileError? rootError))
        {
            return new WorkspaceFileOutcome<WorkspaceListResultDto>(null, rootError);
        }

        if (!TryResolveTarget(
                rootFull,
                normalizedRelativePath,
                out string fullPath,
                out bool exists,
                out WorkspaceFileError? pathError))
        {
            return new WorkspaceFileOutcome<WorkspaceListResultDto>(null, pathError);
        }

        if (!exists)
        {
            return NotFound<WorkspaceListResultDto>();
        }

        if (!Directory.Exists(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceListResultDto>(
                null,
                new WorkspaceFileError("WorkspaceNotDirectory", "The workspace path is not a directory.", 400));
        }

        if (IsReparsePoint(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceListResultDto>(
                null,
                new WorkspaceFileError("DeniedEscape", "The workspace path is a link or reparse point.", 403));
        }

        var entries = new List<WorkspaceListEntryDto>();
        bool truncated = false;
        int enumerated = 0;
        try
        {
            foreach (FileSystemInfo entry in new DirectoryInfo(fullPath).EnumerateFileSystemInfos())
            {
                enumerated++;
                if (enumerated > MaximumEnumeratedEntries)
                {
                    truncated = true;
                    break;
                }

                if (IsSecretSegment(entry.Name) || IsReparsePoint(entry.FullName))
                {
                    continue;
                }

                string kind = entry is DirectoryInfo ? "directory" : "file";
                long? size = entry is FileInfo file ? file.Length : null;
                entries.Add(new WorkspaceListEntryDto(
                    entry.Name,
                    $"{normalizedRelativePath}/{entry.Name}",
                    kind,
                    size));
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return new WorkspaceFileOutcome<WorkspaceListResultDto>(
                null,
                new WorkspaceFileError("WorkspaceUnavailable", "The workspace directory could not be listed.", 409));
        }

        entries.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        if (entries.Count > MaximumListEntries)
        {
            truncated = true;
            entries.RemoveRange(MaximumListEntries, entries.Count - MaximumListEntries);
        }

        return new WorkspaceFileOutcome<WorkspaceListResultDto>(
            new WorkspaceListResultDto(workspaceId, normalizedRelativePath, truncated, entries),
            null);
    }

    public static WorkspaceFileOutcome<WorkspaceStatResultDto> Stat(
        string workspaceId,
        string rootPath,
        string normalizedRelativePath)
    {
        if (!TryResolveRoot(rootPath, out string rootFull, out WorkspaceFileError? rootError))
        {
            return new WorkspaceFileOutcome<WorkspaceStatResultDto>(null, rootError);
        }

        if (!TryResolveTarget(
                rootFull,
                normalizedRelativePath,
                out string fullPath,
                out bool exists,
                out WorkspaceFileError? pathError))
        {
            return new WorkspaceFileOutcome<WorkspaceStatResultDto>(null, pathError);
        }

        if (!exists)
        {
            return NotFound<WorkspaceStatResultDto>();
        }

        if (IsReparsePoint(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceStatResultDto>(
                null,
                new WorkspaceFileError("DeniedEscape", "The workspace path is a link or reparse point.", 403));
        }

        try
        {
            if (Directory.Exists(fullPath))
            {
                return new WorkspaceFileOutcome<WorkspaceStatResultDto>(
                    new WorkspaceStatResultDto(workspaceId, normalizedRelativePath, "directory", null, null),
                    null);
            }

            var info = new FileInfo(fullPath);
            string sha = ComputeSha256(fullPath);
            return new WorkspaceFileOutcome<WorkspaceStatResultDto>(
                new WorkspaceStatResultDto(workspaceId, normalizedRelativePath, "file", info.Length, sha),
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new WorkspaceFileOutcome<WorkspaceStatResultDto>(
                null,
                new WorkspaceFileError("WorkspaceUnavailable", "The workspace path could not be inspected.", 409));
        }
    }

    public static WorkspaceFileOutcome<WorkspaceReadResultDto> Read(
        string workspaceId,
        string rootPath,
        string normalizedRelativePath)
    {
        if (!TryResolveRoot(rootPath, out string rootFull, out WorkspaceFileError? rootError))
        {
            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(null, rootError);
        }

        if (!TryResolveTarget(
                rootFull,
                normalizedRelativePath,
                out string fullPath,
                out bool exists,
                out WorkspaceFileError? pathError))
        {
            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(null, pathError);
        }

        if (!exists)
        {
            return NotFound<WorkspaceReadResultDto>();
        }

        if (Directory.Exists(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                null,
                new WorkspaceFileError("WorkspaceNotFile", "The workspace path is a directory.", 400));
        }

        if (IsReparsePoint(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                null,
                new WorkspaceFileError("DeniedEscape", "The workspace path is a link or reparse point.", 403));
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length > MaximumTextBytes)
            {
                return TooLarge<WorkspaceReadResultDto>();
            }

            byte[] bytes;
            using (var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.SequentialScan))
            {
                // Recheck the path and link status at open time.
                if (IsReparsePoint(fullPath) || !IsUnderRoot(rootFull, fullPath))
                {
                    return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                        null,
                        new WorkspaceFileError("DeniedEscape", "The workspace path escaped or became a link.", 403));
                }

                bytes = ReadBounded(stream, MaximumTextBytes, out bool exceeded);
                if (exceeded)
                {
                    return TooLarge<WorkspaceReadResultDto>();
                }
            }

            if (!TryDecodeText(bytes, out string text))
            {
                return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                    null,
                    new WorkspaceFileError("WorkspaceBinaryUnsupported", "Only bounded UTF-8 text files are supported.", 400));
            }

            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                new WorkspaceReadResultDto(
                    workspaceId,
                    normalizedRelativePath,
                    bytes.Length,
                    Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    text),
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new WorkspaceFileOutcome<WorkspaceReadResultDto>(
                null,
                new WorkspaceFileError("WorkspaceUnavailable", "The workspace file could not be read.", 409));
        }
    }

    public static WorkspaceFileOutcome<WorkspaceWriteResultDto> Write(
        string workspaceId,
        string rootPath,
        string normalizedRelativePath,
        string? content,
        string? expectedSha256,
        bool createOnly)
    {
        if (content is null
            || content.Contains('\0', StringComparison.Ordinal)
            || content.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t')))
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                null,
                new WorkspaceFileError("InvalidRequest", "The workspace write content is invalid.", 400));
        }

        byte[] data = Encoding.UTF8.GetBytes(content);
        if (data.Length > MaximumTextBytes)
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceFileTooLarge", "The workspace write exceeds the text size limit.", 413));
        }

        string? expected = null;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            expected = expectedSha256.Trim().ToLowerInvariant();
            if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("InvalidRequest", "expectedSha256 must be a 64-character hex digest.", 400));
            }
        }

        if (!TryResolveRoot(rootPath, out string rootFull, out WorkspaceFileError? rootError))
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(null, rootError);
        }

        if (!TryResolveTarget(
                rootFull,
                normalizedRelativePath,
                out string fullPath,
                out bool exists,
                out WorkspaceFileError? pathError))
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(null, pathError);
        }

        if (exists)
        {
            if (Directory.Exists(fullPath))
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("WorkspaceNotFile", "The workspace path is a directory.", 400));
            }

            if (IsReparsePoint(fullPath))
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("DeniedEscape", "The workspace path is a link or reparse point.", 403));
            }

            if (createOnly)
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("WorkspaceAlreadyExists", "The workspace file already exists.", 409));
            }

            if (expected is null)
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError(
                        "WorkspaceHashRequired",
                        "Overwriting an existing workspace file requires expectedSha256.",
                        409));
            }

            string currentHash;
            try
            {
                currentHash = ComputeSha256(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("WorkspaceUnavailable", "The workspace file could not be verified.", 409));
            }

            if (!string.Equals(currentHash, expected, StringComparison.Ordinal))
            {
                return HashMismatch();
            }
        }
        else if (expected is not null)
        {
            return HashMismatch();
        }

        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent) || IsReparsePoint(parent))
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceNotFound", "The parent directory does not exist.", 404));
        }

        string tempPath = Path.Combine(parent, $".sereinwhile-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var temp = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                temp.Write(data, 0, data.Length);
                temp.Flush(flushToDisk: true);
            }

            // Recheck the target path immediately before the atomic rename.
            if (!TryResolveTarget(
                    rootFull,
                    normalizedRelativePath,
                    out string recheckedFull,
                    out bool recheckedExists,
                    out WorkspaceFileError? recheckError)
                || !string.Equals(recheckedFull, fullPath, PathComparison))
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    recheckError ?? new WorkspaceFileError("DeniedEscape", "The workspace path changed during write.", 403));
            }

            if (IsReparsePoint(recheckedFull) || IsReparsePoint(parent) || !IsUnderRoot(rootFull, recheckedFull))
            {
                return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                    null,
                    new WorkspaceFileError("DeniedEscape", "The workspace path escaped or became a link.", 403));
            }

            if (recheckedExists)
            {
                if (createOnly)
                {
                    return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                        null,
                        new WorkspaceFileError("WorkspaceAlreadyExists", "The workspace file already exists.", 409));
                }

                if (expected is null || !string.Equals(ComputeSha256(recheckedFull), expected, StringComparison.Ordinal))
                {
                    return HashMismatch();
                }
            }
            else if (expected is not null)
            {
                return HashMismatch();
            }

            File.Move(tempPath, fullPath, overwrite: recheckedExists);
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                new WorkspaceWriteResultDto(
                    workspaceId,
                    normalizedRelativePath,
                    data.Length,
                    Convert.ToHexStringLower(SHA256.HashData(data)),
                    Created: !recheckedExists),
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new WorkspaceFileOutcome<WorkspaceWriteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceUnavailable", "The workspace file could not be written.", 409));
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of the same-directory temp file.
            }
        }
    }

    public static async Task<WorkspaceFileOutcome<WorkspaceExecuteResultDto>> ExecuteAsync(
        string workspaceId,
        string rootPath,
        string normalizedRelativePath,
        WorkspaceCommandDefinition command,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        if (!TryResolveRoot(rootPath, out string rootFull, out WorkspaceFileError? rootError))
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(null, rootError);
        }

        if (!TryResolveTarget(
                rootFull,
                normalizedRelativePath,
                out string fullPath,
                out bool exists,
                out WorkspaceFileError? pathError))
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(null, pathError);
        }

        if (!exists)
        {
            return NotFound<WorkspaceExecuteResultDto>();
        }

        if (!Directory.Exists(fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceNotDirectory", "The execution working directory must be a directory.", 400));
        }

        if (IsReparsePoint(fullPath) || !IsUnderRoot(rootFull, fullPath))
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(
                null,
                new WorkspaceFileError("DeniedEscape", "The execution working directory is a link or escaped.", 403));
        }

        if (!File.Exists(command.Executable))
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceExecutionUnavailable", "The configured command is unavailable.", 409));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = command.Executable,
            WorkingDirectory = fullPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in command.FixedArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Clear();
        foreach (string key in new[] { "SystemRoot", "WINDIR" })
        {
            string? value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(value))
            {
                startInfo.Environment[key] = value;
            }
        }

        using Process? process = StartProcess(startInfo);
        if (process is null)
        {
            return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(
                null,
                new WorkspaceFileError("WorkspaceExecutionUnavailable", "The configured command could not start.", 409));
        }

        bool outputTruncated = false;
        bool timedOut = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(command.MaxExecutionSeconds));
        Task<BoundedOutput> stdoutTask = ReadProcessOutputAsync(
            process.StandardOutput.BaseStream,
            command.MaxOutputBytes,
            () =>
            {
                outputTruncated = true;
                KillProcessTree(process);
            },
            timeout.Token);
        Task<BoundedOutput> stderrTask = ReadProcessOutputAsync(
            process.StandardError.BaseStream,
            command.MaxOutputBytes,
            () =>
            {
                outputTruncated = true;
                KillProcessTree(process);
            },
            timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                KillProcessTree(process);
                throw;
            }

            timedOut = true;
            KillProcessTree(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
        }
        finally
        {
            if (process.HasExited == false)
            {
                KillProcessTree(process);
            }
        }

        BoundedOutput stdout = await AwaitOutputAsync(stdoutTask, timeout.Token).ConfigureAwait(false);
        BoundedOutput stderr = await AwaitOutputAsync(stderrTask, timeout.Token).ConfigureAwait(false);
        int? exitCode = null;
        try
        {
            exitCode = process.HasExited ? process.ExitCode : null;
        }
        catch (InvalidOperationException)
        {
            exitCode = null;
        }

        return new WorkspaceFileOutcome<WorkspaceExecuteResultDto>(
            new WorkspaceExecuteResultDto(
                workspaceId,
                command.Name,
                normalizedRelativePath,
                timedOut || outputTruncated ? null : exitCode,
                stdout.Text,
                stderr.Text,
                timedOut,
                outputTruncated),
            null);
    }

    private static Process? StartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or InvalidOperationException
            or IOException)
        {
            return null;
        }
    }

    private static async Task<BoundedOutput> ReadProcessOutputAsync(
        Stream stream,
        int maxBytes,
        Action onExceeded,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[4096];
        using var collected = new MemoryStream();
        bool truncated = false;
        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                int remaining = maxBytes - checked((int)collected.Length);
                if (read > remaining)
                {
                    if (remaining > 0)
                    {
                        collected.Write(buffer, 0, remaining);
                    }

                    truncated = true;
                    onExceeded();
                    break;
                }

                collected.Write(buffer, 0, read);
            }
        }
        catch (Exception exception) when (exception is IOException
            or System.ObjectDisposedException
            or OperationCanceledException)
        {
            // Stream closed after process exit/kill or timeout; return bounded output.
        }

        return new BoundedOutput(
            Encoding.UTF8.GetString(collected.GetBuffer(), 0, checked((int)collected.Length)),
            truncated);
    }

    private static async Task<BoundedOutput> AwaitOutputAsync(
        Task<BoundedOutput> task,
        CancellationToken cancellationToken)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            return new BoundedOutput(string.Empty, Truncated: true);
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            // Process already exited or cannot be killed.
        }
    }

    private static bool TryResolveTarget(
        string rootFull,
        string normalizedRelativePath,
        out string fullPath,
        out bool exists,
        out WorkspaceFileError? error)
    {
        fullPath = rootFull;
        exists = false;
        error = null;
        if (!WorkspaceRuntime.TryNormalizeRelative(normalizedRelativePath, out string normalized, out _))
        {
            error = new WorkspaceFileError("DeniedInvalid", "The workspace relative path is invalid.", 403);
            return false;
        }

        string[] segments = normalized.Split('/');
        string current = rootFull;
        for (int index = 0; index < segments.Length; index++)
        {
            current = Path.Combine(current, segments[index]);
            string candidate;
            try
            {
                candidate = Path.GetFullPath(current);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                error = new WorkspaceFileError("DeniedInvalid", "The workspace relative path is invalid.", 403);
                return false;
            }

            if (!IsUnderRoot(rootFull, candidate))
            {
                error = new WorkspaceFileError("DeniedEscape", "The workspace path escapes the registered root.", 403);
                return false;
            }

            bool segmentExists = File.Exists(candidate) || Directory.Exists(candidate);
            if (segmentExists)
            {
                if (IsReparsePoint(candidate))
                {
                    error = new WorkspaceFileError("DeniedEscape", "The workspace path contains a link or reparse point.", 403);
                    return false;
                }

                bool last = index == segments.Length - 1;
                if (!last && !Directory.Exists(candidate))
                {
                    error = new WorkspaceFileError("WorkspaceNotDirectory", "A workspace path parent is not a directory.", 400);
                    return false;
                }
            }
            else if (index < segments.Length - 1)
            {
                error = new WorkspaceFileError("WorkspaceNotFound", "A parent directory does not exist.", 404);
                return false;
            }

            current = candidate;
            if (index == segments.Length - 1)
            {
                fullPath = candidate;
                exists = segmentExists;
            }
        }

        return true;
    }

    private static bool TryDecodeText(byte[] bytes, out string text)
    {
        text = string.Empty;
        if (bytes.Contains((byte)0))
        {
            return false;
        }

        try
        {
            text = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static byte[] ReadBounded(Stream stream, int maxBytes, out bool exceeded)
    {
        exceeded = false;
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        while (true)
        {
            int read = stream.Read(chunk, 0, chunk.Length);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                exceeded = true;
                return Array.Empty<byte>();
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 8192,
            FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool IsReparsePoint(string path)
    {
        bool isDirectory = Directory.Exists(path);
        bool isFile = File.Exists(path);
        if (!isDirectory && !isFile)
        {
            return false;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            return isDirectory
                ? new DirectoryInfo(path).LinkTarget is not null
                : new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsUnderRoot(string rootFull, string candidate)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(rootFull, candidate);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return relative.Length > 0
            && relative != "."
            && !Path.IsPathRooted(relative)
            && !relative.Equals("..", StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, PathComparison)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, PathComparison);
    }

    private static WorkspaceFileOutcome<T> NotFound<T>() where T : class =>
        new(null, new WorkspaceFileError("WorkspaceNotFound", "The workspace path was not found.", 404));

    private static WorkspaceFileOutcome<T> TooLarge<T>() where T : class =>
        new(null, new WorkspaceFileError("WorkspaceFileTooLarge", "The workspace file exceeds the text size limit.", 413));

    private static WorkspaceFileOutcome<WorkspaceWriteResultDto> HashMismatch() =>
        new(
            null,
            new WorkspaceFileError(
                "WorkspaceHashMismatch",
                "The workspace file hash does not match expectedSha256.",
                409));

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private sealed record BoundedOutput(string Text, bool Truncated);
}
