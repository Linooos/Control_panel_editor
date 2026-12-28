using System.Text;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Strict query-string decoder for Hub routes. Percent escapes must be valid
/// UTF-8; duplicate keys are preserved so each route can enforce its exact
/// multiplicity and unknown-parameter rules.
/// </summary>
internal sealed class HubQuery
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly Dictionary<string, List<string>> _values;

    private HubQuery(Dictionary<string, List<string>> values)
    {
        _values = values;
    }

    public int Count => _values.Count;
    public bool Has(string name) => _values.ContainsKey(name);
    public IReadOnlyList<string>? Values(string name) => _values.TryGetValue(name, out var list) ? list : null;

    public static HubQuery Parse(string? raw)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(raw))
        {
            string[] segments = raw.Split('&', StringSplitOptions.None);
            foreach (string segment in segments)
            {
                if (segment.Length == 0) continue;
                int eq = segment.IndexOf('=');
                string keyRaw = eq >= 0 ? segment[..eq] : segment;
                string valueRaw = eq >= 0 ? segment[(eq + 1)..] : "";
                string key = Decode(keyRaw);
                string value = Decode(valueRaw);
                if (!values.TryGetValue(key, out List<string>? list))
                {
                    list = new List<string>(1);
                    values[key] = list;
                }
                list.Add(value);
            }
        }
        return new HubQuery(values);
    }

    public void EnsureNone()
    {
        if (_values.Count > 0)
            throw HubApiException.BadRequest("bad_request", "unknown query parameter");
    }

    public void EnsureOnly(params string[] allowed)
    {
        foreach (string key in _values.Keys)
        {
            bool ok = false;
            foreach (string name in allowed)
            {
                if (string.Equals(key, name, StringComparison.Ordinal))
                {
                    ok = true;
                    break;
                }
            }
            if (!ok) throw HubApiException.BadRequest("bad_request", "unknown query parameter");
        }
    }

    private static string Decode(string raw)
    {
        var bytes = new List<byte>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '+')
            {
                bytes.Add((byte)' ');
                continue;
            }
            if (ch == '%')
            {
                if (i + 2 >= raw.Length)
                    throw HubApiException.BadRequest("bad_request", "invalid query encoding");
                int hi = Hex(raw[i + 1]);
                int lo = Hex(raw[i + 2]);
                if (hi < 0 || lo < 0)
                    throw HubApiException.BadRequest("bad_request", "invalid query encoding");
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
                continue;
            }
            if (ch > 0x7E || ch < 0x20)
                throw HubApiException.BadRequest("bad_request", "invalid query character");
            bytes.Add((byte)ch);
        }
        try
        {
            return StrictUtf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            throw HubApiException.BadRequest("bad_request", "invalid query encoding");
        }
    }

    private static int Hex(char ch)
    {
        if (ch >= '0' && ch <= '9') return ch - '0';
        if (ch >= 'a' && ch <= 'f') return ch - 'a' + 10;
        if (ch >= 'A' && ch <= 'F') return ch - 'A' + 10;
        return -1;
    }
}
