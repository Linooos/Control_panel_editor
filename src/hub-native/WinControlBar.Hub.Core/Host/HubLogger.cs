using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Thread-safe, secret-redacting Hub logger. It writes compact JSON lines to
/// stderr (unless disabled for --background) and optionally to a rotating file
/// (about 1 MiB, rotated to <c>.1</c>). Request/response bodies, Authorization
/// and bridge headers are never passed to this class. All emitted lines are
/// sanitized against every known role token and the state directory.
/// </summary>
public sealed class HubLogger : IDisposable
{
    public const long DefaultMaxFileBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly object _gate = new();
    private readonly string? _filePath;
    private readonly bool _consoleEnabled;
    private readonly string? _stateDir;
    private readonly IReadOnlyList<string> _secrets;
    private readonly long _maxFileBytes;
    private bool _disposed;

    public HubLogger(
        string? filePath,
        bool consoleEnabled,
        IEnumerable<string>? secrets = null,
        string? stateDir = null,
        long maxFileBytes = DefaultMaxFileBytes)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _consoleEnabled = consoleEnabled;
        _stateDir = string.IsNullOrWhiteSpace(stateDir) ? null : stateDir;
        _maxFileBytes = maxFileBytes > 0 ? maxFileBytes : DefaultMaxFileBytes;

        var values = new List<string>();
        if (secrets is not null)
        {
            foreach (string secret in secrets)
            {
                if (string.IsNullOrEmpty(secret)) continue;
                values.Add(secret);
                string upper = secret.ToUpperInvariant();
                if (!string.Equals(upper, secret, StringComparison.Ordinal))
                    values.Add(upper);
            }
        }
        _secrets = values
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();
    }

    public string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string sanitized = text;
        foreach (string secret in _secrets)
            sanitized = sanitized.Replace(secret, "[redacted]", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(_stateDir))
            sanitized = sanitized.Replace(_stateDir, "<state-dir>", StringComparison.OrdinalIgnoreCase);
        return sanitized;
    }

    public void Info(string eventName, IReadOnlyDictionary<string, object?>? fields = null) =>
        Write(eventName, fields);

    public void Access(string method, string path, int status, double elapsedMs)
    {
        string cleanPath = path;
        int query = cleanPath.IndexOf('?');
        if (query >= 0) cleanPath = cleanPath[..query];
        Write("http", new Dictionary<string, object?>
        {
            ["method"] = method,
            ["path"] = Sanitize(cleanPath),
            ["status"] = status,
            ["ms"] = Math.Round(elapsedMs, 1),
        });
    }

    public void Exception(string eventName, Exception exception, IReadOnlyDictionary<string, object?>? fields = null)
    {
        var merged = new Dictionary<string, object?>();
        if (fields is not null)
        {
            foreach (var pair in fields) merged[pair.Key] = pair.Value;
        }
        merged["errorType"] = exception.GetType().Name;
        string message = Sanitize(exception.Message);
        if (message.Length > 240) message = message[..240];
        merged["detail"] = message;
        Write(eventName, merged);
    }

    private void Write(string eventName, IReadOnlyDictionary<string, object?>? fields)
    {
        lock (_gate)
        {
            if (_disposed) return;

            var line = new Dictionary<string, object?>
            {
                ["ts"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                ["event"] = eventName,
            };
            if (fields is not null)
            {
                foreach (var pair in fields)
                {
                    if (pair.Key is "ts" or "event") continue;
                    line[pair.Key] = pair.Value;
                }
            }

            string text;
            try
            {
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(line);
                text = StrictUtf8.GetString(json);
            }
            catch
            {
                text = "{\"ts\":\"" + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                    + "\",\"event\":\"" + Sanitize(eventName) + "\",\"detail\":\"log_fields_unserializable\"}";
            }

            text = Sanitize(text);
            if (_consoleEnabled)
            {
                try
                {
                    Console.Error.WriteLine("WCB-HUB2 " + text);
                    Console.Error.Flush();
                }
                catch
                {
                    // Console output failure never affects the Hub.
                }
            }

            if (_filePath is not null)
                AppendFile(text);
        }
    }

    private void AppendFile(string line)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath!);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var info = new FileInfo(_filePath!);
            if (info.Exists && info.Length >= _maxFileBytes)
            {
                try
                {
                    string rotated = _filePath! + ".1";
                    File.Move(_filePath!, rotated, overwrite: true);
                }
                catch
                {
                    // If rotation fails, keep appending to the current file.
                }
            }

            byte[] bytes = Utf8NoBom.GetBytes(line + "\n");
            using var stream = new FileStream(
                _filePath!, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.None);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
        catch
        {
            // Logging is best-effort and must never crash or leak request data.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
