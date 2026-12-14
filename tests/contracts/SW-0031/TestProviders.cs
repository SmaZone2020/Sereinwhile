using System.Runtime.CompilerServices;
using Sereinwhile.ModelProvider;

namespace SW0031.ModelProviderChecks;

internal sealed class SuccessModelProvider : IModelProvider
{
    private readonly int _inputTokens;
    private readonly int _outputTokens;
    private readonly string _text;

    public SuccessModelProvider(int inputTokens = 100, int outputTokens = 50, string text = "ok")
    {
        _inputTokens = inputTokens;
        _outputTokens = outputTokens;
        _text = text;
    }

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new ModelTextDelta(_text);
        yield return new ModelUsageReported(new ModelUsage(_inputTokens, _outputTokens));
        yield return new ModelStreamCompleted("stop");
    }
}

internal sealed class MissingUsageModelProvider : IModelProvider
{
    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new ModelTextDelta("text-without-usage");
        yield return new ModelStreamCompleted("stop");
    }
}

internal sealed class FailingModelProvider : IModelProvider
{
    private readonly ModelProviderErrorCode _code;

    public FailingModelProvider(ModelProviderErrorCode code = ModelProviderErrorCode.UpstreamUnavailable)
    {
        _code = code;
    }

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new ModelStreamFailed(new ModelProviderFailure(_code, "Synthetic provider failure."));
    }
}

internal sealed class BlockingModelProvider : IModelProvider
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started;

    public int Started => Volatile.Read(ref _started);

    public void Release() => _gate.TrySetResult();

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _started);
        await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        yield return new ModelTextDelta("ok");
        yield return new ModelUsageReported(new ModelUsage(100, 50));
        yield return new ModelStreamCompleted("stop");
    }
}

internal sealed class CancelledModelProvider : IModelProvider
{
    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        yield return new ModelStreamCompleted("unreachable");
    }
}
