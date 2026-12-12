using System.ComponentModel;
using System.Diagnostics;

namespace NativeWindowProbe.Tests;

internal static class Program
{
    private const string ExpectedWindowTitle = "Sereinwhile SW-0005 Native Window Probe";

    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine(
                "Usage: dotnet run --project NativeWindowProbe.Tests.csproj -- <NativeWindowProbe.exe> [timeout-seconds]");
            return 2;
        }

        string executablePath = Path.GetFullPath(args[0]);
        if (!File.Exists(executablePath))
        {
            Console.Error.WriteLine($"Executable not found: {executablePath}");
            return 2;
        }

        int timeoutSeconds = 30;
        if (args.Length == 2 && (!int.TryParse(args[1], out timeoutSeconds) || timeoutSeconds <= 0))
        {
            Console.Error.WriteLine($"Invalid timeout: {args[1]}");
            return 2;
        }

        if (!NativeMethods.EnsurePerMonitorV2())
        {
            Console.Error.WriteLine("The test process could not enable PerMonitorV2 DPI awareness.");
            return 3;
        }

        using Process process = Launch(executablePath);
        IntPtr windowHandle = IntPtr.Zero;

        try
        {
            windowHandle = WaitForMainWindow(process, TimeSpan.FromSeconds(timeoutSeconds));
            ProbeReport report = new();
            WindowProbe.Run(process, windowHandle, ExpectedWindowTitle, report);
            return report.PrintSummary();
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or Win32Exception)
        {
            Console.Error.WriteLine($"Probe failed before assertions completed: {exception.Message}");
            return 1;
        }
        finally
        {
            CloseProcess(process, windowHandle);
        }
    }

    private static Process Launch(string executablePath)
    {
        ProcessStartInfo startInfo = new(executablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory,
        };

        try
        {
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Process.Start returned no process for {executablePath}.");
        }
        catch (Win32Exception)
        {
            startInfo.UseShellExecute = true;
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Process.Start returned no process for {executablePath}.");
        }
    }

    private static IntPtr WaitForMainWindow(Process process, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"The application exited with code {process.ExitCode} before showing a window.");
            }

            process.Refresh();
            IntPtr windowHandle = process.MainWindowHandle;
            if (windowHandle == IntPtr.Zero)
            {
                windowHandle = FindVisibleWindow(process.Id);
            }

            if (windowHandle != IntPtr.Zero
                && NativeMethods.IsWindowVisible(windowHandle)
                && NativeMethods.GetWindowTitle(windowHandle).Length > 0)
            {
                return windowHandle;
            }

            Thread.Sleep(100);
        }

        throw new TimeoutException($"No visible main window appeared within {timeout.TotalSeconds:0} seconds.");
    }

    private static IntPtr FindVisibleWindow(int processId)
    {
        IntPtr found = IntPtr.Zero;

        _ = NativeMethods.EnumWindows(
            (IntPtr windowHandle, IntPtr lParam) =>
            {
                _ = NativeMethods.GetWindowThreadProcessId(windowHandle, out uint windowProcessId);
                if (windowProcessId == processId
                    && NativeMethods.IsWindowVisible(windowHandle)
                    && NativeMethods.GetWindowTitle(windowHandle).Length > 0)
                {
                    found = windowHandle;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        return found;
    }

    private static void CloseProcess(Process process, IntPtr windowHandle)
    {
        try
        {
            if (!process.HasExited)
            {
                if (windowHandle != IntPtr.Zero)
                {
                    _ = NativeMethods.PostMessage(
                        windowHandle,
                        NativeMethods.WmClose,
                        IntPtr.Zero,
                        IntPtr.Zero);
                    _ = process.WaitForExit(10_000);
                }

                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    _ = process.WaitForExit(5_000);
                }
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            Console.Error.WriteLine($"Cleanup warning: {exception.Message}");
        }
    }
}
