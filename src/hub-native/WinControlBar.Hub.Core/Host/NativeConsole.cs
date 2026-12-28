using System.Runtime.InteropServices;
using System.Text;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Console bootstrap for the Windows GUI-subsystem Hub executable. A WinExe has
/// no console of its own, so a foreground CLI run temporarily attaches to the
/// invoking terminal; background autostart never attaches and never creates a
/// window. Standard handles that were redirected (pipe/file) are preserved.
/// </summary>
public static class NativeConsole
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypePipe = 0x0003;

    public readonly record struct PreparePlan(bool Attach, bool BindOutput, bool BindError);

    /// <summary>
    /// Pure policy used by <see cref="Prepare"/> and unit tests. Background runs
    /// never attach or bind. A foreground run attaches only when it has no
    /// console yet; each non-redirected output stream is rebound after attach.
    /// Redirection itself does not suppress attach because smoke/Ctrl+Break and
    /// callback error output still need the parent's console when available.
    /// </summary>
    public static PreparePlan Plan(
        bool background,
        bool alreadyAttached,
        bool stdoutRedirected,
        bool stderrRedirected)
    {
        if (background)
            return new PreparePlan(false, false, false);
        return new PreparePlan(
            Attach: !alreadyAttached,
            BindOutput: !stdoutRedirected,
            BindError: !stderrRedirected);
    }

    /// <summary>
    /// Attaches a foreground WinExe to the parent console, if one exists, and
    /// rebinds .NET's stdout/stderr writers to it. Failure is non-fatal: double-
    /// clicking the exe has no parent console and simply discards textual output.
    /// </summary>
    public static bool Prepare(bool background)
    {
        if (!OperatingSystem.IsWindows() || background)
            return false;

        IntPtr originalOut = GetStdHandle(StdOutputHandle);
        IntPtr originalErr = GetStdHandle(StdErrorHandle);
        bool stdoutRedirected = IsRedirected(originalOut);
        bool stderrRedirected = IsRedirected(originalErr);
        bool alreadyAttached = IsConsoleHandle(originalOut) || IsConsoleHandle(originalErr) ||
                               GetConsoleWindow() != IntPtr.Zero || GetConsoleCP() != 0;
        PreparePlan plan = Plan(background, alreadyAttached, stdoutRedirected, stderrRedirected);

        bool attached = alreadyAttached;
        if (plan.Attach)
        {
            try
            {
                attached = AttachConsole(AttachParentProcess);
            }
            catch
            {
                attached = false;
            }
        }
        if (!attached)
            return false;

        // AttachConsole must never steal an existing pipe/file redirection.
        if (stdoutRedirected)
            SetStdHandle(StdOutputHandle, originalOut);
        if (stderrRedirected)
            SetStdHandle(StdErrorHandle, originalErr);

        if (plan.BindOutput)
            BindOutput();
        if (plan.BindError)
            BindError();
        return true;
    }

    private static void BindOutput()
    {
        try
        {
            var stream = Console.OpenStandardOutput();
            if (!ReferenceEquals(stream, Stream.Null))
            {
                Console.SetOut(TextWriter.Synchronized(
                    new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }));
            }
        }
        catch
        {
            // Best effort: CLI output must never block startup.
        }
    }

    private static void BindError()
    {
        try
        {
            var stream = Console.OpenStandardError();
            if (!ReferenceEquals(stream, Stream.Null))
            {
                Console.SetError(TextWriter.Synchronized(
                    new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }));
            }
        }
        catch
        {
            // Best effort: CLI output must never block startup.
        }
    }

    private static bool IsRedirected(IntPtr handle)
    {
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return false;
        uint type = GetFileType(handle) & 0xFF;
        return type == FileTypeDisk || type == FileTypePipe;
    }

    private static bool IsConsoleHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return false;
        return GetConsoleMode(handle, out _);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleCP();
}
