namespace SW0011.MotivationChecks;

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

    public static void Close(double expected, double actual, double tolerance, string message)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > tolerance)
        {
            throw new CheckFailedException(
                $"{message} Expected {expected} +/- {tolerance}; actual {actual}.");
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
            throw new CheckFailedException(
                $"{message} Expected {typeof(TException).Name}, got {exception.GetType().Name}.");
        }

        throw new CheckFailedException($"{message} Expected {typeof(TException).Name}.");
    }
}

internal sealed class CheckFailedException(string message) : Exception(message);
