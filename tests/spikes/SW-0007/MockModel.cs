using System;
using System.Globalization;

namespace PromptProbe;

// Synthetic quota signal. Raised deterministically when a mock invocation would
// exceed the remaining token budget.
internal sealed class BudgetExhaustedException : Exception
{
    public BudgetExhaustedException()
    {
    }

    public BudgetExhaustedException(string message)
        : base(message)
    {
    }

    public BudgetExhaustedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal sealed record MockResult(string ModuleId, string Output, long InputTokens, long OutputTokens);

// Deterministic, cancellable mock model. It never makes external calls, honors the
// supplied CancellationToken, and fails fast on budget exhaustion. Untrusted binding
// values contribute only to input cost; they are never interpolated into output.
internal sealed class MockModel
{
    public const long FixedOutputTokens = 8;

    private long _remainingTokens;

    public MockModel(long initialBudgetTokens)
    {
        if (initialBudgetTokens < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialBudgetTokens));
        }

        _remainingTokens = initialBudgetTokens;
    }

    public long RemainingTokens => _remainingTokens;

    public long EstimateInputTokens(string text) => Math.Max(1, text.Length / 4);

    public MockResult Run(PromptModule module, Bindings bindings, System.Threading.CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        long input = EstimateInputTokens(module.PromptText) + EstimateInputTokens(bindings.SerializedJson);
        long total = input + FixedOutputTokens;
        if (_remainingTokens < total)
        {
            throw new BudgetExhaustedException(
                $"Budget exhausted for '{module.Entry.Id}': need {total.ToString(CultureInfo.InvariantCulture)}, "
                + $"have {_remainingTokens.ToString(CultureInfo.InvariantCulture)}.");
        }

        _remainingTokens -= total;
        return new MockResult(module.Entry.Id, ProduceOutput(module), input, FixedOutputTokens);
    }

    private static string ProduceOutput(PromptModule module)
    {
        if (module.Entry.Mode == OutputMode.Structured)
        {
            string schema = module.OutputSchemaJson
                ?? throw new InvalidOperationException($"Structured module '{module.Entry.Id}' has no schema.");

            string instance = SchemaInstanceFactory.CreateMinimalInstance(schema);
            OutputSchema.Validate(schema, instance);
            return instance;
        }

        // Instruction-layer: a deterministic acknowledgement derived only from the
        // module identity, so untrusted data can never become instructions.
        return "ack";
    }
}
