namespace Sereinwhile.Contracts.SW0058;

internal sealed class CheckFailedException(string message) : Exception(message);

internal static class Check
{
    public static void True(bool value, string message)
    {
        if (!value)
        {
            throw new CheckFailedException($"expected true: {message}");
        }
    }

    public static void False(bool value, string message)
    {
        if (value)
        {
            throw new CheckFailedException($"expected false: {message}");
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
        where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException($"{message}: expected '{expected}', got '{actual}'");
        }
    }

    public static void Contains(string needle, string haystack, string message)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new CheckFailedException($"{message}: expected to contain '{needle}'");
        }
    }

    public static void NotContains(string needle, string haystack, string message)
    {
        if (haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new CheckFailedException($"{message}: should not contain '{needle}'");
        }
    }

    public static TException Throws<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            throw new CheckFailedException(
                $"{message}: expected {typeof(TException).Name}, got {exception.GetType().Name}: {exception.Message}");
        }

        throw new CheckFailedException($"{message}: expected {typeof(TException).Name}, but no exception was thrown");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string message)
        where TException : Exception
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (TException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            throw new CheckFailedException(
                $"{message}: expected {typeof(TException).Name}, got {exception.GetType().Name}: {exception.Message}");
        }

        throw new CheckFailedException($"{message}: expected {typeof(TException).Name}, but no exception was thrown");
    }
}
