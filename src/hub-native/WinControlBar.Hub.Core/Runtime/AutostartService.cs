using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>Fixed, token-free autostart error codes.</summary>
public static class AutostartErrorCodes
{
    public const string InvalidExecutable = "autostart_invalid_executable";
    public const string InvalidStateDir = "autostart_invalid_state_dir";
    public const string RegistryError = "autostart_registry_error";
    public const string ValueWrongType = "autostart_value_wrong_type";
}

/// <summary>Raw view of the single Run value owned by the Hub.</summary>
public readonly record struct AutostartRegistryValue(bool Exists, bool IsRegSz, string? Value);

/// <summary>Result of a query or mutation; never contains secrets.</summary>
public sealed record AutostartState(
    bool Installed,
    bool UpToDate,
    bool Changed,
    string? Command,
    string? ExpectedCommand,
    string? LastError);

/// <summary>
/// Registry seam. The real implementation is <see cref="CurrentUserRunRegistry"/> (HKCU Run only);
/// unit tests use an in-memory fake so the development machine's autostart is never touched.
/// </summary>
public interface IAutostartRegistry
{
    AutostartRegistryValue GetValue(string valueName);
    void SetString(string valueName, string value);
    bool DeleteValue(string valueName);
}

/// <summary>
/// Pure canonical command builder for the per-user Run value. Only the executable path, the
/// fixed <c>--background</c> flag and an optional canonical <c>--state-dir</c> may appear;
/// arbitrary optional arguments/paths are rejected instead of being quoted into the command.
/// </summary>
public static class AutostartCommand
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "WinControlBar.Hub";
    public const string AppValueName = "WinControlBar";
    public const string BackgroundArgument = "--background";
    public const string StateDirArgument = "--state-dir";

    public static string DefaultStateDir() => HubCommandLine.DefaultStateDir();

    public static bool TryBuild(
        string? executablePath,
        string? stateDir,
        string? defaultStateDir,
        out string command,
        out string? errorCode)
    {
        command = "";
        if (!TryNormalizeExecutable(executablePath, out string exe))
        {
            errorCode = AutostartErrorCodes.InvalidExecutable;
            return false;
        }

        string? normalizedStateDir = null;
        if (stateDir is not null && stateDir.Length > 0)
        {
            if (!TryNormalizeDirectory(stateDir, out string dir))
            {
                errorCode = AutostartErrorCodes.InvalidStateDir;
                return false;
            }

            string defaultNorm = "";
            if (!string.IsNullOrWhiteSpace(defaultStateDir) && TryNormalizeDirectory(defaultStateDir, out string givenDefault))
            {
                defaultNorm = givenDefault;
            }
            else
            {
                try { defaultNorm = Path.TrimEndingDirectorySeparator(DefaultStateDir()); }
                catch (Exception) { defaultNorm = ""; }
            }

            if (defaultNorm.Length == 0 || !string.Equals(dir, defaultNorm, StringComparison.OrdinalIgnoreCase))
                normalizedStateDir = dir;
        }

        var builder = new StringBuilder();
        builder.Append(QuoteArgument(exe)).Append(' ').Append(BackgroundArgument);
        if (normalizedStateDir is not null)
            builder.Append(' ').Append(StateDirArgument).Append(' ').Append(QuoteArgument(normalizedStateDir));
        command = builder.ToString();
        errorCode = null;
        return true;
    }

    /// <summary>
    /// Quotes one already-validated argument using CommandLineToArgvW rules: surrounding double
    /// quotes, and trailing backslashes doubled so the closing quote stays a delimiter.
    /// Rejects embedded quotes and control characters.
    /// </summary>
    public static string QuoteArgument(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (char c in value)
        {
            if (c == '"' || c < 0x20 || c == 0x7F)
                throw new ArgumentException("value contains characters that cannot be safely quoted", nameof(value));
        }
        int trailingBackslashes = 0;
        for (int i = value.Length - 1; i >= 0 && value[i] == '\\'; i--) trailingBackslashes++;
        return trailingBackslashes == 0
            ? "\"" + value + "\""
            : "\"" + value + new string('\\', trailingBackslashes) + "\"";
    }

    private static bool TryNormalizeExecutable(string? path, out string normalized)
    {
        normalized = "";
        if (!TryGetSafeAbsolutePath(path, out string full)) return false;
        if (Path.EndsInDirectorySeparator(full)) return false;
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        normalized = full;
        return true;
    }

    private static bool TryNormalizeDirectory(string? path, out string normalized)
    {
        normalized = "";
        if (!TryGetSafeAbsolutePath(path, out string full)) return false;
        try { normalized = Path.TrimEndingDirectorySeparator(full); }
        catch (Exception) { return false; }
        return normalized.Length > 0;
    }

    private static bool TryGetSafeAbsolutePath(string? path, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        foreach (char c in path)
        {
            if (c == '"' || c < 0x20 || c == 0x7F) return false;
        }
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return false;
        }
        if (full.Length == 0) return false;
        foreach (char c in full)
        {
            if (c == '"' || c < 0x20 || c == 0x7F) return false;
        }
        return true;
    }
}

/// <summary>
/// Per-user logon autostart for the Hub (HKCU Run value <c>WinControlBar.Hub</c>). This is not a
/// Windows service and never touches HKLM, scheduled tasks or the App's own <c>WinControlBar</c>
/// value. Construction and <see cref="Query"/> never write; only explicit
/// <see cref="Enable"/>/<see cref="Disable"/> calls mutate the value.
/// </summary>
public sealed class AutostartService
{
    private readonly IAutostartRegistry _registry;
    private readonly string? _executablePath;
    private readonly string? _stateDir;
    private readonly string? _defaultStateDir;

    public AutostartService(
        IAutostartRegistry registry,
        string? executablePath,
        string? stateDir = null,
        string? defaultStateDir = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _executablePath = executablePath;
        _stateDir = stateDir;
        _defaultStateDir = defaultStateDir;
    }

    /// <summary>
    /// The only factory bound to the real HKCU Run key and the current process executable.
    /// Callers must invoke it explicitly from a lifecycle command ("autostart install|remove|status")
    /// or an installer/App action; Hub startup never calls it on its own.
    /// </summary>
    public static AutostartService CreateCurrentUser(string? stateDir = null)
        => new(new CurrentUserRunRegistry(), Environment.ProcessPath, stateDir, AutostartCommand.DefaultStateDir());

    public AutostartState Query()
    {
        bool built = AutostartCommand.TryBuild(_executablePath, _stateDir, _defaultStateDir, out string expected, out string? buildError);
        string? expectedOrNull = built ? expected : null;
        try
        {
            AutostartRegistryValue value = _registry.GetValue(AutostartCommand.ValueName);
            if (!value.Exists)
                return new AutostartState(false, false, false, null, expectedOrNull, buildError);
            bool upToDate = built && value.IsRegSz && string.Equals(value.Value, expected, StringComparison.Ordinal);
            string? error = buildError ?? (value.IsRegSz ? null : AutostartErrorCodes.ValueWrongType);
            return new AutostartState(true, upToDate, false, value.Value, expectedOrNull, error);
        }
        catch (Exception)
        {
            return new AutostartState(false, false, false, null, expectedOrNull, AutostartErrorCodes.RegistryError);
        }
    }

    public AutostartState Enable()
    {
        bool built = AutostartCommand.TryBuild(_executablePath, _stateDir, _defaultStateDir, out string expected, out string? buildError);
        if (!built)
            return ErrorState(null, buildError ?? AutostartErrorCodes.InvalidExecutable);
        try
        {
            AutostartRegistryValue current = _registry.GetValue(AutostartCommand.ValueName);
            if (current.Exists && current.IsRegSz && string.Equals(current.Value, expected, StringComparison.Ordinal))
                return new AutostartState(true, true, false, current.Value, expected, null);
            _registry.SetString(AutostartCommand.ValueName, expected);
            return new AutostartState(true, true, true, expected, expected, null);
        }
        catch (Exception)
        {
            return ErrorState(expected, AutostartErrorCodes.RegistryError);
        }
    }

    public AutostartState Disable()
    {
        bool built = AutostartCommand.TryBuild(_executablePath, _stateDir, _defaultStateDir, out string expected, out _);
        try
        {
            bool deleted = _registry.DeleteValue(AutostartCommand.ValueName);
            return new AutostartState(false, false, deleted, null, built ? expected : null, null);
        }
        catch (Exception)
        {
            return ErrorState(built ? expected : null, AutostartErrorCodes.RegistryError);
        }
    }

    private AutostartState ErrorState(string? expected, string errorCode)
    {
        try
        {
            AutostartRegistryValue value = _registry.GetValue(AutostartCommand.ValueName);
            if (!value.Exists)
                return new AutostartState(false, false, false, null, expected, errorCode);
            bool upToDate = expected is not null && value.IsRegSz && string.Equals(value.Value, expected, StringComparison.Ordinal);
            return new AutostartState(true, upToDate, false, value.Value, expected, errorCode);
        }
        catch (Exception)
        {
            return new AutostartState(false, false, false, null, expected, errorCode);
        }
    }
}

/// <summary>
/// Real HKCU\Software\Microsoft\Windows\CurrentVersion\Run access via advapi32 P/Invoke
/// (BCL-only; Core targets net10.0 without the Microsoft.Win32.Registry package).
/// Only the value name passed by <see cref="AutostartService"/> is read, written or deleted.
/// </summary>
public sealed class CurrentUserRunRegistry : IAutostartRegistry
{
    private const uint KeyQueryValue = 0x0001;
    private const uint KeySetValue = 0x0002;
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMoreData = 234;
    private const int MaxValueBytes = 65536;

    // Predefined HKEY_CURRENT_USER: (HKEY)(LONG)0x80000001, sign-extended on 64-bit like winreg.h.
    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegCreateKeyExW(
        IntPtr hKey,
        string lpSubKey,
        uint reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        IntPtr lpSecurityAttributes,
        out IntPtr phkResult,
        out uint lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(
        IntPtr hKey,
        string lpValueName,
        IntPtr lpReserved,
        out uint lpType,
        byte[]? lpData,
        ref uint lpcbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegSetValueExW(
        IntPtr hKey,
        string lpValueName,
        uint reserved,
        uint dwType,
        byte[] lpData,
        uint cbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegDeleteValueW(IntPtr hKey, string lpValueName);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegCloseKey(IntPtr hKey);

    public AutostartRegistryValue GetValue(string valueName)
    {
        ArgumentNullException.ThrowIfNull(valueName);
        int rc = RegOpenKeyExW(HkeyCurrentUser, AutostartCommand.RunKeyPath, 0, KeyQueryValue, out IntPtr key);
        if (rc == ErrorFileNotFound) return new AutostartRegistryValue(false, false, null);
        if (rc != ErrorSuccess) throw new Win32Exception(rc);
        try
        {
            uint size = 0;
            uint type = 0;
            rc = RegQueryValueExW(key, valueName, IntPtr.Zero, out type, null, ref size);
            if (rc == ErrorFileNotFound) return new AutostartRegistryValue(false, false, null);
            if (rc != ErrorSuccess && rc != ErrorMoreData) throw new Win32Exception(rc);
            if (size > MaxValueBytes) throw new Win32Exception(ErrorMoreData);

            string? text = null;
            if (type == RegSz || type == RegExpandSz)
            {
                byte[] buffer = new byte[Math.Max(size, 2u)];
                uint bufferSize = (uint)buffer.Length;
                rc = RegQueryValueExW(key, valueName, IntPtr.Zero, out type, buffer, ref bufferSize);
                if (rc == ErrorFileNotFound) return new AutostartRegistryValue(false, false, null);
                if (rc != ErrorSuccess) throw new Win32Exception(rc);
                int usable = (int)Math.Min(bufferSize, (uint)buffer.Length) & ~1;
                text = Encoding.Unicode.GetString(buffer, 0, usable).TrimEnd('\0');
            }
            return new AutostartRegistryValue(true, type == RegSz, text);
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    public void SetString(string valueName, string value)
    {
        ArgumentNullException.ThrowIfNull(valueName);
        ArgumentNullException.ThrowIfNull(value);
        const uint access = KeyQueryValue | KeySetValue;
        int rc = RegOpenKeyExW(HkeyCurrentUser, AutostartCommand.RunKeyPath, 0, access, out IntPtr key);
        if (rc == ErrorFileNotFound)
        {
            rc = RegCreateKeyExW(HkeyCurrentUser, AutostartCommand.RunKeyPath, 0, null, 0, access, IntPtr.Zero, out key, out _);
        }
        if (rc != ErrorSuccess) throw new Win32Exception(rc);
        try
        {
            byte[] data = Encoding.Unicode.GetBytes(value + "\0");
            rc = RegSetValueExW(key, valueName, 0, RegSz, data, (uint)data.Length);
            if (rc != ErrorSuccess) throw new Win32Exception(rc);
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    public bool DeleteValue(string valueName)
    {
        ArgumentNullException.ThrowIfNull(valueName);
        const uint access = KeyQueryValue | KeySetValue;
        int rc = RegOpenKeyExW(HkeyCurrentUser, AutostartCommand.RunKeyPath, 0, access, out IntPtr key);
        if (rc == ErrorFileNotFound) return false;
        if (rc != ErrorSuccess) throw new Win32Exception(rc);
        try
        {
            rc = RegDeleteValueW(key, valueName);
            if (rc == ErrorSuccess) return true;
            if (rc == ErrorFileNotFound) return false;
            throw new Win32Exception(rc);
        }
        finally
        {
            RegCloseKey(key);
        }
    }
}
