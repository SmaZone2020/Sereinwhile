namespace SW0018.WorkspaceChecks;

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailedException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException($"{message} Expected: {expected}; actual: {actual}.");
        }
    }

    public static void Throws<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception exception)
        {
            throw new CheckFailedException($"{message} Unexpected {exception.GetType().Name}.");
        }

        throw new CheckFailedException($"{message} No exception was thrown.");
    }
}

internal sealed class CheckFailedException(string message) : Exception(message);
