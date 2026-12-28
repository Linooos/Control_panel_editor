using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Json;

/// <summary>
/// Strict RFC 8259 JSON gate used by every native Hub JSON entry point:
/// UTF-8 without BOM, no duplicate object keys, no NaN/Infinity tokens, bounded
/// nesting depth, no trailing data, and a hard input byte bound. After the scan
/// the same bytes are returned as a normal <see cref="JsonDocument"/> for typed,
/// fail-closed closed-set validation by callers.
/// </summary>
public static class StrictJson
{
    public const int DefaultMaxBytes = 256 * 1024;
    public const int DefaultMaxDepth = 16;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static JsonDocument Parse(
        byte[] raw,
        int maxBytes = DefaultMaxBytes,
        int maxDepth = DefaultMaxDepth,
        string sizeCode = "payload_too_large",
        int sizeStatus = 413)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length > maxBytes)
            throw new HubApiException(sizeStatus, sizeCode, "JSON body exceeds the configured byte limit");

        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw HubApiException.Validation("invalid_json", "$", "body is not strict UTF-8");
        }

        new Scanner(text, maxDepth).Validate();

        try
        {
            return JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64,
            });
        }
        catch (JsonException)
        {
            // The strict scanner and System.Text.Json should agree; fail closed if not.
            throw HubApiException.Validation("invalid_json", "$", "body is not valid JSON");
        }
    }

    /// <summary>Validates strictness without retaining a JsonDocument.</summary>
    public static void Validate(
        byte[] raw,
        int maxBytes = DefaultMaxBytes,
        int maxDepth = DefaultMaxDepth,
        string sizeCode = "payload_too_large",
        int sizeStatus = 413)
    {
        using JsonDocument _ = Parse(raw, maxBytes, maxDepth, sizeCode, sizeStatus);
    }

    private sealed class Scanner
    {
        private const int NestingGuard = 256;
        private readonly string _text;
        private readonly int _maxDepth;
        private int _index;
        private int _nesting;

        public Scanner(string text, int maxDepth)
        {
            _text = text;
            _maxDepth = maxDepth;
        }

        public void Validate()
        {
            SkipWhitespace();
            if (_index >= _text.Length)
                throw Invalid();
            ParseValue(0);
            SkipWhitespace();
            if (_index != _text.Length)
                throw Invalid();
        }

        private void ParseValue(int depth)
        {
            if (depth > _maxDepth)
                throw new HubApiException(422, "too_deep", "JSON nesting exceeds the configured depth", "$");
            SkipWhitespace();
            if (_index >= _text.Length)
                throw Invalid();

            if (StartsWith("NaN"))
            {
                _index += 3;
                throw NonFinite("NaN");
            }
            if (StartsWith("Infinity"))
            {
                _index += 8;
                throw NonFinite("Infinity");
            }
            if (StartsWith("-Infinity"))
            {
                _index += 9;
                throw NonFinite("-Infinity");
            }

            char c = _text[_index];
            if (c == '{' || c == '[')
            {
                if (_nesting >= NestingGuard)
                    throw new HubApiException(422, "too_deep", "JSON nesting exceeds the configured depth", "$");
                _nesting++;
                try
                {
                    if (c == '{')
                        ParseObject(depth);
                    else
                        ParseArray(depth);
                }
                finally
                {
                    _nesting--;
                }
                return;
            }

            switch (c)
            {
                case '"':
                    ParseString();
                    return;
                case 't':
                    MatchLiteral("true");
                    return;
                case 'f':
                    MatchLiteral("false");
                    return;
                case 'n':
                    MatchLiteral("null");
                    return;
                default:
                    if (c == '-' || IsDigit(c))
                    {
                        ParseNumber();
                        return;
                    }
                    throw Invalid();
            }
        }

        private void ParseObject(int depth)
        {
            _index++;
            SkipWhitespace();
            if (TryConsume('}'))
                return;

            var keys = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                SkipWhitespace();
                if (_index >= _text.Length || _text[_index] != '"')
                    throw Invalid();
                string key = ParseString();
                if (!keys.Add(key))
                    throw new HubApiException(422, "duplicate_key", "duplicate object key", "$." + key);
                SkipWhitespace();
                if (!TryConsume(':'))
                    throw Invalid();
                SkipWhitespace();
                ParseValue(depth + 1);
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume('}'))
                    return;
                throw Invalid();
            }
        }

        private void ParseArray(int depth)
        {
            _index++;
            SkipWhitespace();
            if (TryConsume(']'))
                return;

            while (true)
            {
                SkipWhitespace();
                ParseValue(depth + 1);
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume(']'))
                    return;
                throw Invalid();
            }
        }

        private string ParseString()
        {
            _index++;
            var builder = new StringBuilder();
            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == '"')
                    return builder.ToString();
                if (c == '\\')
                {
                    if (_index >= _text.Length)
                        throw Invalid();
                    char escape = _text[_index++];
                    switch (escape)
                    {
                        case '"':
                        case '\\':
                        case '/':
                            builder.Append(escape);
                            break;
                        case 'b':
                            builder.Append('\b');
                            break;
                        case 'f':
                            builder.Append('\f');
                            break;
                        case 'n':
                            builder.Append('\n');
                            break;
                        case 'r':
                            builder.Append('\r');
                            break;
                        case 't':
                            builder.Append('\t');
                            break;
                        case 'u':
                        {
                            if (_index + 4 > _text.Length)
                                throw Invalid();
                            int code = 0;
                            for (int j = 0; j < 4; j++)
                            {
                                int digit = HexValue(_text[_index++]);
                                if (digit < 0)
                                    throw Invalid();
                                code = (code << 4) | digit;
                            }
                            builder.Append((char)code);
                            break;
                        }
                        default:
                            throw Invalid();
                    }
                }
                else if (c < 0x20)
                {
                    throw Invalid();
                }
                else
                {
                    builder.Append(c);
                }
            }
            throw Invalid();
        }

        private void ParseNumber()
        {
            if (_text[_index] == '-')
                _index++;
            if (_index >= _text.Length)
                throw Invalid();

            if (_text[_index] == '0')
            {
                _index++;
                if (_index < _text.Length && IsDigit(_text[_index]))
                    throw Invalid();
            }
            else if (_text[_index] >= '1' && _text[_index] <= '9')
            {
                _index++;
                while (_index < _text.Length && IsDigit(_text[_index]))
                    _index++;
            }
            else
            {
                throw Invalid();
            }

            if (_index < _text.Length && _text[_index] == '.')
            {
                _index++;
                int digits = _index;
                while (_index < _text.Length && IsDigit(_text[_index]))
                    _index++;
                if (_index == digits)
                    throw Invalid();
            }
            if (_index < _text.Length && (_text[_index] == 'e' || _text[_index] == 'E'))
            {
                _index++;
                if (_index < _text.Length && (_text[_index] == '+' || _text[_index] == '-'))
                    _index++;
                int digits = _index;
                while (_index < _text.Length && IsDigit(_text[_index]))
                    _index++;
                if (_index == digits)
                    throw Invalid();
            }
        }

        private void MatchLiteral(string literal)
        {
            if (_index + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
            {
                throw Invalid();
            }
            _index += literal.Length;
        }

        private bool StartsWith(string value) =>
            _index + value.Length <= _text.Length &&
            string.CompareOrdinal(_text, _index, value, 0, value.Length) == 0;

        private bool TryConsume(char expected)
        {
            if (_index < _text.Length && _text[_index] == expected)
            {
                _index++;
                return true;
            }
            return false;
        }

        private void SkipWhitespace()
        {
            while (_index < _text.Length)
            {
                char c = _text[_index];
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                    break;
                _index++;
            }
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= 'a' && c <= 'f')
                return c - 'a' + 10;
            if (c >= 'A' && c <= 'F')
                return c - 'A' + 10;
            return -1;
        }

        private static HubApiException Invalid() =>
            HubApiException.Validation("invalid_json", "$", "body is not valid JSON");

        private static HubApiException NonFinite(string token) =>
            new(422, "non_finite_number", "non-finite JSON number token: " + token, "$");
    }
}
