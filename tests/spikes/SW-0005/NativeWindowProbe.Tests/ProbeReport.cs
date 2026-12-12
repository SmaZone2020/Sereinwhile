namespace NativeWindowProbe.Tests;

internal sealed class ProbeReport
{
    private readonly List<(string Name, string Details)> _passed = [];
    private readonly List<(string Name, string Details)> _failed = [];
    private readonly List<(string Name, string Reason)> _skipped = [];

    public void Pass(string name, string details)
    {
        _passed.Add((name, details));
        Console.WriteLine($"PASS  {name}: {details}");
    }

    public void Fail(string name, string details)
    {
        _failed.Add((name, details));
        Console.WriteLine($"FAIL  {name}: {details}");
    }

    public void Skip(string name, string reason)
    {
        _skipped.Add((name, reason));
        Console.WriteLine($"SKIP  {name}: {reason}");
    }

    public void Info(string name, string details)
    {
        Console.WriteLine($"INFO  {name}: {details}");
    }

    public int PrintSummary()
    {
        Console.WriteLine();
        Console.WriteLine($"Summary: {_passed.Count} passed, {_failed.Count} failed, {_skipped.Count} skipped.");

        foreach ((string name, string details) in _failed)
        {
            Console.WriteLine($"FAILED  {name}: {details}");
        }

        foreach ((string name, string reason) in _skipped)
        {
            Console.WriteLine($"SKIPPED {name}: {reason}");
        }

        return _failed.Count == 0 ? 0 : 1;
    }
}
