using Sereinwhile.Cognition;

namespace SW0010.CognitiveChecks;

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class CountingConsciousnessWorker(IConsciousnessWorker inner) : IConsciousnessWorker
{
    public int Calls { get; private set; }

    public ValueTask<IReadOnlyList<CognitiveProposal>> ProposeAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        Calls++;
        return inner.ProposeAsync(state, cognitiveEvent, cancellationToken);
    }
}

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
            throw new CheckFailedException(
                $"{message} Expected {typeof(TException).Name}, got {exception.GetType().Name}.");
        }

        throw new CheckFailedException($"{message} Expected {typeof(TException).Name}.");
    }
}

internal sealed class CheckFailedException(string message) : Exception(message);
