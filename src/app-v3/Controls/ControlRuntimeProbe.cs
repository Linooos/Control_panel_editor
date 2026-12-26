using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinControlBar.App.Controls;

public sealed record ControlRuntimeProbeResult(bool Ok, string Code, ControlRuntimeInfo? Runtime);

/// <summary>
/// Probes an Operator-selected real Python executable without any draft code.
/// Timeout kills the whole spawned probe tree. This is not a sandbox and does
/// not claim network isolation.
/// </summary>
public static class ControlRuntimeProbe
{
    private const int MaxOutputChars = 4096;
    private const string InfoScript =
        "import sys,json;print(json.dumps({'version':'.'.join(map(str,sys.version_info[:3])),'executable':sys.executable,'implementation':sys.implementation.name}))";

    public static async Task<ControlRuntimeProbeResult> ProbeAsync(string? selectedPath, TimeSpan? timeout = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(selectedPath) || !Path.IsPathFullyQualified(selectedPath))
                return Fail("runtime_not_absolute");
            string path = Path.GetFullPath(selectedPath);
            string leaf = Path.GetFileName(path);
            if (!string.Equals(leaf, "python.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(leaf, "py.exe", StringComparison.OrdinalIgnoreCase))
                return Fail("runtime_not_python_exe");
            if (path.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase))
                return Fail("runtime_store_placeholder");
            if (!File.Exists(path) || Directory.Exists(path)) return Fail("runtime_missing");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Fail("runtime_reparse_rejected");

            var psi = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-I");
            psi.ArgumentList.Add("-B");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(InfoScript);
            psi.Environment.Clear();
            string root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            psi.Environment["SystemRoot"] = root;
            psi.Environment["WINDIR"] = root;
            psi.Environment["PATH"] = Path.Combine(root, "System32");

            using var process = Process.Start(psi);
            if (process == null) return Fail("runtime_start_failed");
            try { process.StandardInput.Close(); } catch { }
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
            var stdoutTask = ReadLimitedAsync(process.StandardOutput, cts.Token);
            var stderrTask = ReadLimitedAsync(process.StandardError, cts.Token);
            bool timedOut = false;
            try { await process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
            }
            if (timedOut) return Fail("runtime_probe_timeout");
            var (stdout, outOverflow) = await stdoutTask.ConfigureAwait(false);
            var (_, errOverflow) = await stderrTask.ConfigureAwait(false);
            if (outOverflow || errOverflow) return Fail("runtime_probe_output_overflow");
            if (process.ExitCode != 0) return Fail("runtime_probe_exit_nonzero");
            if (string.IsNullOrWhiteSpace(stdout)) return Fail("runtime_probe_empty");
            using var doc = JsonDocument.Parse(stdout.Trim());
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object ||
                !r.TryGetProperty("version", out var vEl) || vEl.ValueKind != JsonValueKind.String ||
                !r.TryGetProperty("executable", out var eEl) || eEl.ValueKind != JsonValueKind.String ||
                !r.TryGetProperty("implementation", out var iEl) || iEl.ValueKind != JsonValueKind.String)
                return Fail("runtime_probe_invalid_json");
            string impl = iEl.GetString()!;
            string version = vEl.GetString()!;
            string exe = eEl.GetString()!;
            if (impl != "cpython") return Fail("runtime_not_cpython");
            var parts = version.Split('.');
            if (parts.Length < 2 || !int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor) ||
                major < 3 || (major == 3 && minor < 10)) return Fail("runtime_version_too_old");
            if (!Path.IsPathFullyQualified(exe) ||
                !string.Equals(Path.GetFullPath(exe), path, StringComparison.OrdinalIgnoreCase))
                return Fail("runtime_probe_path_mismatch");
            byte[] bytes = File.ReadAllBytes(path);
            string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return new ControlRuntimeProbeResult(true, "ok", new ControlRuntimeInfo(path, version, sha));
        }
        catch (JsonException) { return Fail("runtime_probe_invalid_json"); }
        catch (IOException) { return Fail("runtime_probe_io_failed"); }
        catch (UnauthorizedAccessException) { return Fail("runtime_probe_denied"); }
        catch { return Fail("runtime_probe_failed"); }
    }

    private static ControlRuntimeProbeResult Fail(string code) => new(false, code, null);

    private static async Task<(string Text, bool Overflow)> ReadLimitedAsync(StreamReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        char[] buf = new char[512];
        bool overflow = false;
        while (true)
        {
            int n;
            try { n = await reader.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            if (n <= 0) break;
            if (sb.Length + n > MaxOutputChars) { overflow = true; continue; }
            sb.Append(buf, 0, n);
        }
        return (sb.ToString(), overflow);
    }
}
