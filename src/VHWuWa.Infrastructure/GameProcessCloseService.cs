using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VHWuWa.Core.Services;

namespace VHWuWa.Infrastructure;

public sealed record GameCloseResult(int Matched, int Closed, int Remaining, int Failures, int Ignored);

/// <summary>
/// Manual close, initiated by the user's confirmation. No global name-only Kill.
/// Missing process paths and unrelated installations fail closed.
/// </summary>
public static class GameProcessCloseService
{
    private static readonly string[] GameProcessNames = ["Client-Win64-Shipping", "Wuthering Waves"];

    public static GameCloseResult Inspect(string gamePath) => Operate(gamePath, ActionMode.Inspect);
    public static GameCloseResult RequestGracefulClose(string gamePath) => Operate(gamePath, ActionMode.Graceful);
    public static GameCloseResult ForceCloseConfirmed(string gamePath) => Operate(gamePath, ActionMode.Force);

    /// <summary>
    /// Automatically closes running game client processes scoped strictly to <paramref name="gamePath"/>
    /// (graceful WM_CLOSE first, followed by Force if still open) so 1-click install/update never blocks.
    /// </summary>
    public static GameCloseResult EnsureClosedForInstall(string gamePath)
    {
        var initial = Inspect(gamePath);
        if (initial.Matched == 0) return initial;
        var graceful = RequestGracefulClose(gamePath);
        if (graceful.Remaining == 0 && Inspect(gamePath).Matched == 0) return graceful;
        return ForceCloseConfirmed(gamePath);
    }

    private enum ActionMode { Inspect, Graceful, Force }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint processAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    private static string? TryGetExecutablePath(Process process)
    {
        // MainModule commonly fails on elevated/anti-cheat protected game clients even when the
        // caller is elevated. PROCESS_QUERY_LIMITED_INFORMATION is specifically intended for
        // querying the image path without requesting VM/read access.
        if (OperatingSystem.IsWindows())
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
            if (handle != nint.Zero)
            {
                try
                {
                    var buffer = new StringBuilder(32768);
                    var size = buffer.Capacity;
                    if (QueryFullProcessImageName(handle, 0, buffer, ref size) && size > 0)
                        return buffer.ToString();
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }

        try { return process.MainModule?.FileName; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                                   or UnauthorizedAccessException or SystemException)
        {
            return null;
        }
    }

    private static GameCloseResult Operate(string gamePath, ActionMode mode)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath))
            return new GameCloseResult(0, 0, 0, 0, 0);

        var matched = 0;
        var closed = 0;
        var remaining = 0;
        var failures = 0;
        var ignored = 0;

        foreach (var name in GameProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.HasExited) continue;

                        // Resolve the actual executable path, not just the process name. Use the
                        // limited-information Win32 query first so anti-cheat/elevated clients remain verifiable.
                        var fullPath = TryGetExecutablePath(process);
                        if (fullPath is null)
                        {
                            failures++;
                            if (mode != ActionMode.Inspect) remaining++;
                            continue;
                        }
                        if (!GameProcessClosePolicy.IsSelectedGameProcess(gamePath, name, fullPath))
                        {
                            ignored++;
                            continue;
                        }

                        matched++;
                        if (mode == ActionMode.Inspect)
                        {
                            remaining++;
                            continue;
                        }

                        if (mode == ActionMode.Graceful)
                        {
                            // A windowed game can save data in its WM_CLOSE handler.
                            // Without a main window, never silently force-kill.
                            if (process.MainWindowHandle == nint.Zero || !process.CloseMainWindow())
                            {
                                remaining++;
                                continue;
                            }
                        }
                        else
                        {
                            // Revalidate the path at the last moment before a forced stop.
                            var forcePath = TryGetExecutablePath(process);
                            if (forcePath is null)
                            {
                                failures++;
                                remaining++;
                                continue;
                            }
                            if (!GameProcessClosePolicy.IsSelectedGameProcess(gamePath, name, forcePath))
                            {
                                ignored++;
                                continue;
                            }
                            process.Kill(entireProcessTree: false);
                        }

                        if (process.WaitForExit(mode == ActionMode.Graceful ? 5_000 : 3_000))
                            closed++;
                        else
                            remaining++;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                                                or UnauthorizedAccessException or SystemException)
                    {
                        failures++;
                        if (mode != ActionMode.Inspect) remaining++;
                    }
                }
            }
        }

        return new GameCloseResult(matched, closed, remaining, failures, ignored);
    }
}