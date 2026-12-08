using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FrogHub.Services;

public static class ShellSurfaceDetector
{
    private static readonly HashSet<string> ShellFlyoutProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost",
        "SearchHost",
        "SearchApp",
        "ShellExperienceHost",
        "ShellHost"
    };

    private static readonly HashSet<string> DesktopClasses = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "SHELLDLL_DefView"
    };

    private static readonly HashSet<string> TaskbarClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "TaskListThumbnailWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow"
    };

    private static readonly HashSet<string> ExplorerFolderClasses = new(StringComparer.Ordinal)
    {
        "CabinetWClass",
        "ExploreWClass"
    };

    public static bool IsAllowedSurface(int physX, int physY)
    {
        var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { x = physX, y = physY });
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero)
        {
            root = hwnd;
        }

        var hwndProc = GetProcessNameFromHwnd(hwnd);
        var rootProc = root == hwnd ? hwndProc : GetProcessNameFromHwnd(root);

        if ((!string.IsNullOrEmpty(hwndProc) && ShellFlyoutProcesses.Contains(hwndProc)) ||
            (!string.IsNullOrEmpty(rootProc) && ShellFlyoutProcesses.Contains(rootProc)))
        {
            return true;
        }

        var rootClass = GetWindowClassName(root);

        if (string.Equals(rootProc, "explorer", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(hwndProc, "explorer", StringComparison.OrdinalIgnoreCase))
        {
            if (ExplorerFolderClasses.Contains(rootClass))
            {
                return false;
            }

            var shellHwnd = NativeMethods.GetShellWindow();
            if (shellHwnd != IntPtr.Zero && (hwnd == shellHwnd || root == shellHwnd))
            {
                return true;
            }

            if (DesktopClasses.Contains(rootClass) || TaskbarClasses.Contains(rootClass))
            {
                return true;
            }

            var directClass = string.Empty;
            var parentClass = string.Empty;
            var current = hwnd;
            for (var depth = 0; depth < 6 && current != IntPtr.Zero; depth++)
            {
                var cls = GetWindowClassName(current);
                if (depth == 0) directClass = cls;
                else if (depth == 1) parentClass = cls;

                if (DesktopClasses.Contains(cls) || TaskbarClasses.Contains(cls))
                {
                    return true;
                }

                current = NativeMethods.GetParent(current);
            }

            if (string.Equals(directClass, "SysListView32", StringComparison.Ordinal) &&
                DesktopClasses.Contains(parentClass))
            {
                return true;
            }

            return false;
        }

        if (string.Equals(hwndProc, "wallpaper64", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(hwndProc, "wallpaper32", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        var len = NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    private static string GetProcessNameFromHwnd(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return string.Empty;
        }

        var hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            var sb = new StringBuilder(512);
            var size = (uint)sb.Capacity;
            if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size))
            {
                return Path.GetFileNameWithoutExtension(sb.ToString());
            }
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }

        return string.Empty;
    }
}
