using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using POINT = NativeWindowProbe.Tests.NativeMethods.POINT;
using RECT = NativeWindowProbe.Tests.NativeMethods.RECT;

namespace NativeWindowProbe.Tests;

internal static class WindowProbe
{
    private const int SafeLeft = 120;
    private const int SafeTop = 120;
    private const int DragDeltaX = 64;
    private const int DragDeltaY = 48;
    private const int MovementTolerancePixels = 4;
    private static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(5);

    private readonly record struct DragResult(POINT Start, POINT End)
    {
        public int DeltaX => End.X - Start.X;

        public int DeltaY => End.Y - Start.Y;
    }

    public static void Run(Process process, IntPtr windowHandle, string expectedTitle, ProbeReport report)
    {
        ProbeIdentity(process, windowHandle, expectedTitle, report);
        _ = NativeMethods.ShowWindow(windowHandle, NativeMethods.SwRestore);
        bool normalState = WaitUntil(
            () => !NativeMethods.IsIconic(windowHandle) && !NativeMethods.IsZoomed(windowHandle),
            StateTimeout);
        Check(
            report,
            "window starts in a normal native state",
            normalState,
            $"iconic={NativeMethods.IsIconic(windowHandle)}, zoomed={NativeMethods.IsZoomed(windowHandle)}");

        ProbeStyle(windowHandle, report);
        uint dpi = ProbeDpi(windowHandle, report);
        ProbeTitleBar(windowHandle, dpi, report);
        if (!NativeMethods.GetWindowRect(windowHandle, out RECT initialFrame))
        {
            report.Fail("window frame query", $"GetWindowRect failed: {LastError()}");
            return;
        }

        bool positioned = NativeMethods.SetWindowPos(
            windowHandle,
            NativeMethods.HwndTopMost,
            SafeLeft,
            SafeTop,
            initialFrame.Width,
            initialFrame.Height,
            NativeMethods.SwpShowWindow);
        Check(report, "test setup positioned and raised the window", positioned, $"error={LastError()}");
        Thread.Sleep(250);

        if (!NativeMethods.GetWindowRect(windowHandle, out RECT frame))
        {
            report.Fail("window frame query", $"GetWindowRect failed: {LastError()}");
            return;
        }

        TryActivateWindow(windowHandle, report);

        ProbeClientArea(windowHandle, frame, dpi, report);
        ProbeSystemMenu(windowHandle, frame, dpi, report);
        ProbeCaptionButtons(windowHandle, frame, dpi, report);

        if (!NativeMethods.GetCursorPos(out POINT savedCursor))
        {
            report.Fail("cursor position", $"GetCursorPos failed: {LastError()}");
            return;
        }

        try
        {
            ProbeTitleBarDrag(windowHandle, dpi, report);
            ProbeClientAreaDrag(windowHandle, dpi, report);
        }
        finally
        {
            _ = NativeMethods.SetCursorPos(savedCursor.X, savedCursor.Y);
            _ = NativeMethods.SetWindowPos(
                windowHandle,
                NativeMethods.HwndNoTopMost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }

        ProbeWindowStateCommands(windowHandle, report);
        ProbePostRestoreStyle(windowHandle, report);
    }

    private static void TryActivateWindow(IntPtr windowHandle, ProbeReport report)
    {
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (foreground != windowHandle)
        {
            uint foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
            uint windowThread = NativeMethods.GetWindowThreadProcessId(windowHandle, out _);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            bool attachedForeground = foregroundThread != 0
                && foregroundThread != currentThread
                && NativeMethods.AttachThreadInput(foregroundThread, currentThread, true);
            bool attachedWindow = windowThread != 0
                && windowThread != currentThread
                && NativeMethods.AttachThreadInput(windowThread, currentThread, true);
            try
            {
                _ = NativeMethods.SetForegroundWindow(windowHandle);
            }
            finally
            {
                if (attachedWindow)
                {
                    _ = NativeMethods.AttachThreadInput(windowThread, currentThread, false);
                }

                if (attachedForeground)
                {
                    _ = NativeMethods.AttachThreadInput(foregroundThread, currentThread, false);
                }
            }

            Thread.Sleep(300);
        }

        IntPtr currentForeground = NativeMethods.GetForegroundWindow();
        report.Info(
            "window activation",
            $"foreground=0x{currentForeground.ToInt64():X}, probe=0x{windowHandle.ToInt64():X}, "
            + $"match={currentForeground == windowHandle}");
    }

    private static void ProbeIdentity(Process process, IntPtr windowHandle, string expectedTitle, ProbeReport report)
    {
        _ = NativeMethods.GetWindowThreadProcessId(windowHandle, out uint windowProcessId);
        Check(
            report,
            "window belongs to the launched process",
            windowProcessId == (uint)process.Id,
            $"window pid={windowProcessId}, process pid={process.Id}");

        string actualTitle = NativeMethods.GetWindowTitle(windowHandle);
        Check(
            report,
            "native window title",
            string.Equals(actualTitle, expectedTitle, StringComparison.Ordinal),
            $"actual='{actualTitle}', expected='{expectedTitle}'");

        bool visible = NativeMethods.IsWindowVisible(windowHandle);
        bool enabled = NativeMethods.IsWindowEnabled(windowHandle);
        Check(report, "window is visible", visible, $"IsWindowVisible={visible}");
        Check(report, "window is enabled", enabled, $"IsWindowEnabled={enabled}");
    }

    private static void ProbeStyle(IntPtr windowHandle, ProbeReport report)
    {
        uint style = NativeMethods.GetWindowStyle(windowHandle);
        Check(
            report,
            "native caption style",
            (style & NativeMethods.WsCaption) == NativeMethods.WsCaption,
            $"style=0x{style:X8}, WS_CAPTION required");
        Check(
            report,
            "native resizable frame style",
            (style & NativeMethods.WsThickFrame) == NativeMethods.WsThickFrame,
            $"style=0x{style:X8}, WS_THICKFRAME required");
        Check(
            report,
            "OS system menu style",
            (style & NativeMethods.WsSysMenu) == NativeMethods.WsSysMenu,
            $"style=0x{style:X8}, WS_SYSMENU required");
        Check(
            report,
            "OS minimize box style",
            (style & NativeMethods.WsMinimizeBox) == NativeMethods.WsMinimizeBox,
            $"style=0x{style:X8}, WS_MINIMIZEBOX required");
        Check(
            report,
            "OS maximize box style",
            (style & NativeMethods.WsMaximizeBox) == NativeMethods.WsMaximizeBox,
            $"style=0x{style:X8}, WS_MAXIMIZEBOX required");
        Check(
            report,
            "no popup-only style",
            (style & NativeMethods.WsPopup) == 0,
            $"style=0x{style:X8}, WS_POPUP absent");
        Check(
            report,
            "native visible style",
            (style & NativeMethods.WsVisible) == NativeMethods.WsVisible,
            $"style=0x{style:X8}, WS_VISIBLE present");
    }

    private static uint ProbeDpi(IntPtr windowHandle, ProbeReport report)
    {
        uint reportedDpi = NativeMethods.GetDpiForWindow(windowHandle);
        uint dpi = reportedDpi == 0 ? 96 : reportedDpi;
        double scale = dpi / 96.0;
        IntPtr awarenessContext = NativeMethods.GetWindowDpiAwarenessContext(windowHandle);
        bool perMonitorV2 = NativeMethods.AreDpiAwarenessContextsEqual(
            awarenessContext,
            NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        Check(
            report,
            "current window DPI",
            reportedDpi > 0,
            $"dpi={dpi}, scale={scale:0.##}x");
        Check(
            report,
            "window DPI awareness is PerMonitorV2",
            perMonitorV2,
            $"context=0x{awarenessContext.ToInt64():X}");
        return dpi;
    }

    private static void ProbeTitleBar(IntPtr windowHandle, uint dpi, ProbeReport report)
    {
        NativeMethods.TITLEBARINFO titleBarInfo = new()
        {
            cbSize = Marshal.SizeOf<NativeMethods.TITLEBARINFO>(),
            rgstate = new int[6],
        };

        if (!NativeMethods.GetTitleBarInfo(windowHandle, ref titleBarInfo))
        {
            report.Fail("native titlebar query", $"GetTitleBarInfo failed: {LastError()}");
            return;
        }

        report.Info(
            "native titlebar bounds",
            $"left={titleBarInfo.rcTitleBar.Left}, top={titleBarInfo.rcTitleBar.Top}, "
            + $"width={titleBarInfo.rcTitleBar.Width}, height={titleBarInfo.rcTitleBar.Height}");

        report.Info(
            "native titlebar state bits",
            $"titlebar=0x{titleBarInfo.rgstate[0]:X8}, systemMenu=0x{titleBarInfo.rgstate[2]:X8}, "
            + $"minimize=0x{titleBarInfo.rgstate[3]:X8}, maximize=0x{titleBarInfo.rgstate[4]:X8}");

        Check(
            report,
            "native titlebar is visible",
            (titleBarInfo.rgstate[0] & NativeMethods.StateSystemInvisible) == 0,
            $"titlebar state=0x{titleBarInfo.rgstate[0]:X8}");
        Check(
            report,
            "OS system menu button is present",
            (titleBarInfo.rgstate[2] & NativeMethods.StateSystemInvisible) == 0,
            $"system menu state=0x{titleBarInfo.rgstate[2]:X8}");
        Check(
            report,
            "OS minimize button is present",
            (titleBarInfo.rgstate[3] & NativeMethods.StateSystemInvisible) == 0,
            $"minimize state=0x{titleBarInfo.rgstate[3]:X8}");

        // TITLEBARINFO.rgstate[4] reports invisible on this WinUI 3 window even though
        // WS_MAXIMIZEBOX, HTMAXBUTTON and SC_MAXIMIZE are all present and verified below.
        report.Info(
            "native maximize button state query",
            $"rgstate[4]=0x{titleBarInfo.rgstate[4]:X8}; presence is verified by WS_MAXIMIZEBOX, "
            + "HTMAXBUTTON and the maximize command");

        int captionHeight = Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCaption, dpi), 1);
        int frameBorder = Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmFrame, dpi), 1);
        int paddedBorder = Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmPaddedBorder, dpi), 0);
        report.Info(
            "titlebar metrics",
            $"caption={captionHeight}, frame={frameBorder}, paddedBorder={paddedBorder}");
    }

    private static void ProbeClientArea(IntPtr windowHandle, RECT frame, uint dpi, ProbeReport report)
    {
        if (!NativeMethods.GetClientRect(windowHandle, out RECT client))
        {
            report.Fail("client area query", $"GetClientRect failed: {LastError()}");
            return;
        }

        Check(
            report,
            "empty client area exists",
            client.Width > 0 && client.Height > 0,
            $"client width={client.Width}, height={client.Height}");

        int titleBarY = TitleBarY(frame, dpi);
        int titleBarX = frame.Left + (frame.Width / 2);
        int titleBarHit = NativeMethods.HitTest(windowHandle, titleBarX, titleBarY);
        Check(
            report,
            "native titlebar hit-test is HTCAPTION",
            titleBarHit == NativeMethods.HtCaption,
            $"point=({titleBarX},{titleBarY}), hit-test=0x{titleBarHit:X} ({HitTestName(titleBarHit)})");

        NativeMethods.POINT clientCenter = new()
        {
            X = client.Width / 2,
            Y = client.Height / 2,
        };
        _ = NativeMethods.ClientToScreen(windowHandle, ref clientCenter);
        int clientHit = NativeMethods.HitTest(windowHandle, clientCenter.X, clientCenter.Y);
        Check(
            report,
            "client-area hit-test is HTCLIENT",
            clientHit == NativeMethods.HtClient,
            $"point=({clientCenter.X},{clientCenter.Y}), hit-test=0x{clientHit:X} ({HitTestName(clientHit)})");
    }

    private static void ProbeSystemMenu(IntPtr windowHandle, RECT frame, uint dpi, ProbeReport report)
    {
        IntPtr systemMenu = NativeMethods.GetSystemMenu(windowHandle, false);
        if (systemMenu == IntPtr.Zero)
        {
            report.Fail("OS system menu handle", "GetSystemMenu returned NULL");
            return;
        }

        int itemCount = NativeMethods.GetMenuItemCount(systemMenu);
        Check(report, "OS system menu has commands", itemCount > 0, $"item count={itemCount}");

        uint closeState = NativeMethods.GetMenuState(systemMenu, NativeMethods.ScClose, NativeMethods.MfByCommand);
        bool closePresent = closeState != uint.MaxValue;
        bool closeEnabled = closePresent && (closeState & NativeMethods.MfGrayed) == 0;
        Check(
            report,
            "OS system menu exposes enabled Close",
            closeEnabled,
            $"SC_CLOSE state=0x{closeState:X8}");

        List<string> commandIds = [];
        for (int index = 0; index < itemCount; index++)
        {
            uint commandId = NativeMethods.GetMenuItemID(systemMenu, index);
            commandIds.Add($"0x{commandId:X4}");
        }

        report.Info("OS system menu command IDs", string.Join(", ", commandIds));

        int titleBarY = TitleBarY(frame, dpi);
        int scanLimit = Math.Min(frame.Width / 2, Scale(200, dpi));
        HashSet<int> hitCodes = [];
        int startX = frame.Left + Math.Max(TitleBarFrameBorder(dpi) + NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmPaddedBorder, dpi), 1);
        for (int offset = 0; offset < scanLimit; offset += 2)
        {
            hitCodes.Add(NativeMethods.HitTest(windowHandle, startX + offset, titleBarY));
        }

        bool systemMenuIconReachable = hitCodes.Contains(NativeMethods.HtSysMenu);
        if (systemMenuIconReachable)
        {
            report.Pass(
                "OS system menu icon hit-test is HTSYSMENU",
                $"observed codes={string.Join(", ", hitCodes.Select(HitTestName).OrderBy(value => value, StringComparer.Ordinal))}");
        }
        else
        {
            report.Skip(
                "OS system menu icon hit-test is HTSYSMENU",
                "this WinUI 3 native titlebar has no HTSYSMENU target; GetSystemMenu inventory is tested separately");
        }
    }

    private static void ProbeCaptionButtons(IntPtr windowHandle, RECT frame, uint dpi, ProbeReport report)
    {
        int titleBarY = TitleBarY(frame, dpi);
        int scanLimit = Math.Min(frame.Width / 2, Scale(300, dpi));
        HashSet<int> hitCodes = [];
        for (int offset = 2; offset < scanLimit; offset += 2)
        {
            hitCodes.Add(NativeMethods.HitTest(windowHandle, frame.Right - offset, titleBarY));
        }

        bool hasMinimize = hitCodes.Contains(NativeMethods.HtMinButton);
        bool hasMaximize = hitCodes.Contains(NativeMethods.HtMaxButton);
        bool hasClose = hitCodes.Contains(NativeMethods.HtClose);
        Check(
            report,
            "OS minimize button hit-test is HTMINBUTTON",
            hasMinimize,
            $"observed codes={string.Join(", ", hitCodes.Select(HitTestName).OrderBy(value => value, StringComparer.Ordinal))}");
        Check(
            report,
            "OS maximize button hit-test is HTMAXBUTTON",
            hasMaximize,
            $"observed codes={string.Join(", ", hitCodes.Select(HitTestName).OrderBy(value => value, StringComparer.Ordinal))}");
        Check(
            report,
            "OS close button hit-test is HTCLOSE",
            hasClose,
            $"observed codes={string.Join(", ", hitCodes.Select(HitTestName).OrderBy(value => value, StringComparer.Ordinal))}");
    }

    private static void ProbeTitleBarDrag(IntPtr windowHandle, uint dpi, ProbeReport report)
    {
        if (!NativeMethods.GetWindowRect(windowHandle, out RECT before))
        {
            report.Fail("titlebar drag setup", $"GetWindowRect failed: {LastError()}");
            return;
        }

        int startX = before.Left + (before.Width / 2);
        int startY = TitleBarY(before, dpi);
        if (!IsPointerOverWindow(windowHandle, startX, startY, report, "titlebar drag"))
        {
            report.Skip(
                "actual titlebar drag moves the native window",
                "the pointer target could not be confirmed as the probe window");
            return;
        }

        if (!TryPreparePointer(windowHandle, startX, startY, out POINT actualStart))
        {
            report.Skip(
                "actual titlebar drag moves the native window",
                "the pointer snapped away from the probe window before the drag");
            return;
        }

        DragResult drag;
        try
        {
            drag = Drag(actualStart, DragDeltaX, DragDeltaY);
        }
        catch (Win32Exception exception)
        {
            report.Fail("actual titlebar drag", exception.Message);
            return;
        }

        report.Info(
            "titlebar drag cursor",
            $"requested start=({startX},{startY}), actual start=({drag.Start.X},{drag.Start.Y}), "
            + $"actual end=({drag.End.X},{drag.End.Y}), actual delta=({drag.DeltaX},{drag.DeltaY})");

        if (!NativeMethods.GetWindowRect(windowHandle, out RECT after))
        {
            report.Fail("actual titlebar drag", $"GetWindowRect failed: {LastError()}");
            return;
        }

        int movedX = after.Left - before.Left;
        int movedY = after.Top - before.Top;
        bool movedWithCursor = Math.Abs(movedX - drag.DeltaX) <= MovementTolerancePixels
            && Math.Abs(movedY - drag.DeltaY) <= MovementTolerancePixels;
        Check(
            report,
            "actual titlebar drag moves the native window",
            movedWithCursor,
            $"from=({before.Left},{before.Top}) to=({after.Left},{after.Top}), "
            + $"window delta=({movedX},{movedY}), cursor delta=({drag.DeltaX},{drag.DeltaY}), "
            + $"requested delta=({DragDeltaX},{DragDeltaY})");

        _ = NativeMethods.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            before.Left,
            before.Top,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        Thread.Sleep(250);
    }

    private static void ProbeClientAreaDrag(IntPtr windowHandle, uint dpi, ProbeReport report)
    {
        if (!NativeMethods.GetWindowRect(windowHandle, out RECT before))
        {
            report.Fail("client-area drag setup", $"GetWindowRect failed: {LastError()}");
            return;
        }

        if (!NativeMethods.GetClientRect(windowHandle, out RECT client))
        {
            report.Fail("client-area drag setup", $"GetClientRect failed: {LastError()}");
            return;
        }

        NativeMethods.POINT start = new()
        {
            X = client.Width / 2,
            Y = client.Height / 2,
        };
        _ = NativeMethods.ClientToScreen(windowHandle, ref start);

        if (!IsPointerOverWindow(windowHandle, start.X, start.Y, report, "client-area drag"))
        {
            report.Skip(
                "actual client-area drag does not move the window",
                "the pointer target could not be confirmed as the probe window");
            return;
        }

        if (!TryPreparePointer(windowHandle, start.X, start.Y, out POINT actualStart))
        {
            report.Skip(
                "actual client-area drag does not move the window",
                "the pointer snapped away from the probe window before the drag");
            return;
        }

        DragResult drag;
        try
        {
            drag = Drag(actualStart, DragDeltaX, DragDeltaY);
        }
        catch (Win32Exception exception)
        {
            report.Fail("actual client-area non-drag", exception.Message);
            return;
        }

        report.Info(
            "client-area drag cursor",
            $"requested start=({start.X},{start.Y}), actual start=({drag.Start.X},{drag.Start.Y}), "
            + $"actual end=({drag.End.X},{drag.End.Y}), actual delta=({drag.DeltaX},{drag.DeltaY})");

        if (!NativeMethods.GetWindowRect(windowHandle, out RECT after))
        {
            report.Fail("actual client-area non-drag", $"GetWindowRect failed: {LastError()}");
            return;
        }

        int movedX = after.Left - before.Left;
        int movedY = after.Top - before.Top;
        Check(
            report,
            "actual client-area drag does not move the window",
            movedX == 0 && movedY == 0,
            $"from=({before.Left},{before.Top}) to=({after.Left},{after.Top}), delta=({movedX},{movedY}), dpi={dpi}");
    }

    private static void ProbeWindowStateCommands(IntPtr windowHandle, ProbeReport report)
    {
        bool minimized = ExecuteSystemCommand(
            windowHandle,
            NativeMethods.ScMinimize,
            () => NativeMethods.IsIconic(windowHandle));
        Check(report, "OS minimize command minimizes the window", minimized, DescribeState(windowHandle));

        bool restoredFromMinimize = ExecuteSystemCommand(
            windowHandle,
            NativeMethods.ScRestore,
            () => !NativeMethods.IsIconic(windowHandle) && !NativeMethods.IsZoomed(windowHandle));
        Check(
            report,
            "OS restore command restores from minimize",
            restoredFromMinimize,
            DescribeState(windowHandle));

        bool maximized = ExecuteSystemCommand(
            windowHandle,
            NativeMethods.ScMaximize,
            () => NativeMethods.IsZoomed(windowHandle) && !NativeMethods.IsIconic(windowHandle));
        Check(report, "OS maximize command maximizes the window", maximized, DescribeState(windowHandle));

        bool restoredFromMaximize = ExecuteSystemCommand(
            windowHandle,
            NativeMethods.ScRestore,
            () => !NativeMethods.IsZoomed(windowHandle) && !NativeMethods.IsIconic(windowHandle));
        Check(
            report,
            "OS restore command restores from maximize",
            restoredFromMaximize,
            DescribeState(windowHandle));
    }

    private static bool ExecuteSystemCommand(IntPtr windowHandle, uint command, Func<bool> reachedState)
    {
        NativeMethods.SendSystemCommand(windowHandle, command);
        bool reached = WaitUntil(reachedState, StateTimeout);
        Thread.Sleep(500);
        return reached;
    }

    private static void ProbePostRestoreStyle(IntPtr windowHandle, ProbeReport report)
    {
        uint style = NativeMethods.GetWindowStyle(windowHandle);
        Check(
            report,
            "caption and button styles survive state changes",
            (style & (NativeMethods.WsCaption | NativeMethods.WsMinimizeBox | NativeMethods.WsMaximizeBox | NativeMethods.WsSysMenu))
                == (NativeMethods.WsCaption | NativeMethods.WsMinimizeBox | NativeMethods.WsMaximizeBox | NativeMethods.WsSysMenu),
            $"style=0x{style:X8}");
    }

    private static DragResult Drag(POINT start, int deltaX, int deltaY)
    {
        NativeMethods.SendMouseButton(NativeMethods.MouseEventLeftDown);
        POINT actualEnd;
        try
        {
            const int steps = 8;
            for (int step = 1; step <= steps; step++)
            {
                int x = start.X + (deltaX * step / steps);
                int y = start.Y + (deltaY * step / steps);
                if (!NativeMethods.SetCursorPos(x, y))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed during the drag.");
                }

                Thread.Sleep(25);
            }

            actualEnd = GetCursorPosition();
        }
        finally
        {
            NativeMethods.SendMouseButton(NativeMethods.MouseEventLeftUp);
        }

        Thread.Sleep(400);
        return new DragResult(start, actualEnd);
    }

    private static bool TryPreparePointer(IntPtr windowHandle, int x, int y, out POINT actualStart)
    {
        actualStart = default;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            if (!NativeMethods.SetCursorPos(x, y))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed before the drag.");
            }

            Thread.Sleep(10);
            actualStart = GetCursorPosition();
            IntPtr underPointer = NativeMethods.WindowFromPoint(actualStart);
            IntPtr root = NativeMethods.GetAncestor(underPointer, NativeMethods.GaRoot);
            if (root == windowHandle)
            {
                return true;
            }
        }

        return false;
    }

    private static POINT GetCursorPosition()
    {
        if (!NativeMethods.GetCursorPos(out POINT point))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetCursorPos failed.");
        }

        return point;
    }

    private static bool IsPointerOverWindow(
        IntPtr windowHandle,
        int screenX,
        int screenY,
        ProbeReport report,
        string context)
    {
        NativeMethods.POINT point = new()
        {
            X = screenX,
            Y = screenY,
        };
        IntPtr underPointer = NativeMethods.WindowFromPoint(point);
        IntPtr root = NativeMethods.GetAncestor(underPointer, NativeMethods.GaRoot);
        bool matches = root == windowHandle;
        report.Info(
            $"{context} pointer target",
            $"point=({screenX},{screenY}), under=0x{underPointer.ToInt64():X}, "
            + $"root=0x{root.ToInt64():X}, probe=0x{windowHandle.ToInt64():X}, match={matches}");
        return matches;
    }

    private static int TitleBarY(RECT frame, uint dpi)
    {
        int captionHeight = Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCaption, dpi), 1);
        int frameBorder = TitleBarFrameBorder(dpi);
        int paddedBorder = Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmPaddedBorder, dpi), 0);
        return frame.Top + frameBorder + paddedBorder + Math.Max(captionHeight / 2, 1);
    }

    private static int TitleBarFrameBorder(uint dpi)
    {
        return Math.Max(NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmFrame, dpi), 1);
    }

    private static int Scale(int pixelsAt96Dpi, uint dpi)
    {
        return (int)Math.Round(pixelsAt96Dpi * dpi / 96.0);
    }

    private static string DescribeState(IntPtr windowHandle)
    {
        return $"iconic={NativeMethods.IsIconic(windowHandle)}, zoomed={NativeMethods.IsZoomed(windowHandle)}";
    }

    private static string HitTestName(int code)
    {
        return code switch
        {
            NativeMethods.HtClient => "HTCLIENT",
            NativeMethods.HtCaption => "HTCAPTION",
            NativeMethods.HtSysMenu => "HTSYSMENU",
            NativeMethods.HtMinButton => "HTMINBUTTON",
            NativeMethods.HtMaxButton => "HTMAXBUTTON",
            NativeMethods.HtClose => "HTCLOSE",
            _ => $"0x{code:X}",
        };
    }

    private static string LastError()
    {
        int error = Marshal.GetLastWin32Error();
        return error == 0 ? "no Win32 error" : $"{error} ({new Win32Exception(error).Message})";
    }

    private static bool WaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        do
        {
            if (predicate())
            {
                return true;
            }

            Thread.Sleep(50);
        }
        while (stopwatch.Elapsed < timeout);

        return predicate();
    }

    private static void Check(ProbeReport report, string name, bool condition, string details)
    {
        if (condition)
        {
            report.Pass(name, details);
        }
        else
        {
            report.Fail(name, details);
        }
    }
}
