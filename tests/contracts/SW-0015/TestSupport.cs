namespace SW0015.CommunicationChecks;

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
}

internal sealed class CheckFailedException(string message) : Exception(message);
