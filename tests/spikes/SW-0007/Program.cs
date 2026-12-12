using System;
using System.Collections.Generic;
using System.IO;

namespace PromptProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length < 1 || string.IsNullOrWhiteSpace(args[0]))
        {
            Console.Error.WriteLine("Usage: PromptProbe <repository-root>");
            return 2;
        }

        string root = Path.GetFullPath(args[0]);
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"Repository root not found: {root}");
            return 2;
        }

        var reporter = new TestReporter();
        try
        {
            SchemaChecks.Run();
            reporter.Pass("schema validator contract checks");
        }
        catch (InvalidOperationException ex)
        {
            reporter.Fail("schema validator contract checks", ex.Message);
        }

        PromptFileLoader loader;
        IReadOnlyList<PromptModule> modules;
        try
        {
            loader = new PromptFileLoader(root);
            modules = loader.LoadAll();
            reporter.Pass("load all 13 prompt modules");
        }
        catch (InvalidDataException)
        {
            reporter.Fail("load all 13 prompt modules", "the prompt catalog was rejected");
            reporter.WriteSummary(Console.Out);
            return 1;
        }

        try
        {
            ProbeTests.Run(modules, root, loader, reporter);
        }
        catch (InvalidOperationException ex)
        {
            reporter.Fail("prompt probe checks", ex.Message);
        }

        try
        {
            DecisionChecks.Run(root, modules, reporter);
        }
        catch (InvalidOperationException ex)
        {
            reporter.Fail("decision output and rollback checks", ex.Message);
        }

        reporter.WriteSummary(Console.Out);
        return reporter.AllPassed ? 0 : 1;
    }
}
