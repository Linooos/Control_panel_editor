using System.Globalization;
using System.Numerics;
using System.Text;

namespace WinControlBar.Hub.Core.Legacy;

/// <summary>
/// Minimal legacy JSON DOM. Legacy v2 keeps Python json semantics: object key
/// order is preserved, duplicate keys are last-wins for HTTP bodies, numbers
/// distinguish integer tokens from decimal/exponent tokens, and floats are
/// parsed as decimal values (like Python json.loads(parse_float=Decimal)).
/// </summary>
public abstract class LJson
{
    public static LNull Null => LNull.Instance;

    public static implicit operator LJson(string? value) => value is null ? LNull.Instance : new LString(value);
    public static implicit operator LJson(bool value) => value ? LBool.True : LBool.False;
    public static implicit operator LJson(int value) => LNumber.FromLong(value);
    public static implicit operator LJson(long value) => LNumber.FromLong(value);
    public static implicit operator LJson(double value) => LNumber.FromDouble(value);

    public abstract LJson DeepClone();
    public bool ValueEquals(LJson? other) => LegacyJsonValueEquals(this, other);

    public string ToJsonString() => LegacyJson.Serialize(this);
    public byte[] ToUtf8Bytes() => LegacyJson.SerializeUtf8(this);

    internal abstract void WriteTo(LegacyJsonWriter writer, bool escapeAscii);

    private static bool LegacyJsonValueEquals(LJson left, LJson? right)
    {
        if (right is null)
            return false;
        if (ReferenceEquals(left, right))
            return true;
        if (left is LNull || right is LNull)
            return left is LNull && right is LNull;
        if (left is LBool lb)
            return right is LBool rb && lb.Value == rb.Value;
        if (left is LString ls)
            return right is LString rs && string.Equals(ls.Value, rs.Value, StringComparison.Ordinal);
        if (left is LNumber ln)
        {
            if (right is not LNumber rn)
                return false;
            if (ln.IsNonFinite || rn.IsNonFinite)
                return ln.IsNonFinite && rn.IsNonFinite && ln.NonFiniteValue.Equals(rn.NonFiniteValue);
            if (ln.TryGetDecimal(out decimal ld) && rn.TryGetDecimal(out decimal rd))
                return ld == rd;
            if (ln.TryGetBigInteger(out BigInteger li) && rn.TryGetBigInteger(out BigInteger ri))
                return li == ri;
            return string.Equals(ln.Raw, rn.Raw, StringComparison.Ordinal);
        }
        if (left is LArray la)
        {
            if (right is not LArray ra || la.Count != ra.Count)
                return false;
            for (int i = 0; i < la.Count; i++)
            {
                if (!la[i].ValueEquals(ra[i]))
                    return false;
            }
            return true;
        }
        if (left is LObject lo)
        {
            if (right is not LObject ro || lo.Count != ro.Count)
                return false;
            foreach (KeyValuePair<string, LJson> kv in lo.Properties)
            {
                if (!ro.TryGetValue(kv.Key, out LJson? rv) || !kv.Value.ValueEquals(rv))
                    return false;
            }
            return true;
        }
        return false;
    }
}

public sealed class LNull : LJson
{
    public static readonly LNull Instance = new();

    private LNull()
    {
    }

    public override LJson DeepClone() => this;

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii) => writer.AppendRaw("null");
}

public sealed class LBool : LJson
{
    public static readonly LBool True = new(true);
    public static readonly LBool False = new(false);

    private LBool(bool value)
    {
        Value = value;
    }

    public bool Value { get; }

    public override LJson DeepClone() => this;

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii) => writer.AppendRaw(Value ? "true" : "false");
}

public sealed class LString : LJson
{
    public LString(string value)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public string Value { get; }

    public override LJson DeepClone() => this;

    public override string ToString() => Value;

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii) => writer.AppendString(Value, escapeAscii);
}

public sealed class LNumber : LJson
{
    private LNumber(string raw, bool isInteger, bool isNonFinite, double nonFiniteValue)
    {
        Raw = raw;
        IsInteger = isInteger;
        IsNonFinite = isNonFinite;
        NonFiniteValue = nonFiniteValue;
    }

    /// <summary>Exact JSON number token (canonical for constructed numbers).</summary>
    public string Raw { get; }
    public bool IsInteger { get; }
    public bool IsNonFinite { get; }
    public double NonFiniteValue { get; }

    public static LNumber FromLong(long value) =>
        new(value.ToString(CultureInfo.InvariantCulture), true, false, 0);

    public static LNumber FromRaw(string raw, bool isInteger) =>
        new(raw, isInteger, false, 0);

    public static LNumber NonFinite(string token, double value) =>
        new(token, false, true, value);

    public static LNumber FromDouble(double value)
    {
        if (double.IsNaN(value))
            return NonFinite("NaN", value);
        if (double.IsPositiveInfinity(value))
            return NonFinite("Infinity", value);
        if (double.IsNegativeInfinity(value))
            return NonFinite("-Infinity", value);
        return new LNumber(LegacyNumberFormat.PythonFloat(value), false, false, 0);
    }

    public static LNumber FromMilli(long milli)
    {
        if (milli % 1000 == 0)
            return FromLong(milli / 1000);
        return FromRaw(LegacyNumberFormat.MilliDecimal(milli), false);
    }

    public static LNumber FromDecimalRaw(decimal value) =>
        new(LegacyNumberFormat.CanonicalDecimal(value), false, false, 0);

    public bool TryGetInt64(out long value)
    {
        value = 0;
        if (!IsInteger || IsNonFinite)
            return false;
        return long.TryParse(Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public bool TryGetBigInteger(out BigInteger value)
    {
        value = BigInteger.Zero;
        if (!IsInteger || IsNonFinite)
            return false;
        return BigInteger.TryParse(Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public bool IsIntValue(long expected)
    {
        if (!IsInteger || IsNonFinite)
            return false;
        if (TryGetInt64(out long value))
            return value == expected;
        if (TryGetBigInteger(out BigInteger big))
            return big == expected;
        return false;
    }

    public bool IsPositiveInt()
    {
        if (!IsInteger || IsNonFinite)
            return false;
        if (TryGetInt64(out long value))
            return value > 0;
        if (TryGetBigInteger(out BigInteger big))
            return big > 0;
        return false;
    }

    public bool TryGetDecimal(out decimal value)
    {
        value = 0m;
        if (IsNonFinite)
            return false;
        return decimal.TryParse(
            Raw,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture,
            out value);
    }

    public bool TryGetDouble(out double value)
    {
        value = 0;
        if (IsNonFinite)
        {
            value = NonFiniteValue;
            return true;
        }
        return double.TryParse(Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public override LJson DeepClone() => this;

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii) => writer.AppendRaw(Raw);
}

public sealed class LArray : LJson
{
    private readonly List<LJson> _items = new();

    public IReadOnlyList<LJson> Items => _items;
    public int Count => _items.Count;

    public LJson this[int index]
    {
        get => _items[index];
        set => _items[index] = value ?? LNull.Instance;
    }

    public LArray Add(LJson? value)
    {
        _items.Add(value ?? LNull.Instance);
        return this;
    }

    public LArray Add(string? value) => Add(value is null ? LNull.Instance : new LString(value));
    public LArray Add(bool value) => Add(value ? LBool.True : LBool.False);
    public LArray Add(int value) => Add(LNumber.FromLong(value));
    public LArray Add(long value) => Add(LNumber.FromLong(value));
    public LArray Add(double value) => Add(LNumber.FromDouble(value));

    public LJson RemoveLast()
    {
        if (_items.Count == 0)
            throw new InvalidOperationException("array is empty");
        LJson item = _items[^1];
        _items.RemoveAt(_items.Count - 1);
        return item;
    }

    public LJson RemoveAt(int index)
    {
        LJson item = _items[index];
        _items.RemoveAt(index);
        return item;
    }

    public override LJson DeepClone()
    {
        var copy = new LArray();
        foreach (LJson item in _items)
            copy._items.Add(item.DeepClone());
        return copy;
    }

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii)
    {
        writer.AppendRaw("[");
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0)
                writer.AppendRaw(",");
            _items[i].WriteTo(writer, escapeAscii);
        }
        writer.AppendRaw("]");
    }
}

public sealed class LObject : LJson
{
    private readonly List<KeyValuePair<string, LJson>> _items = new();

    public IReadOnlyList<KeyValuePair<string, LJson>> Properties => _items;
    public int Count => _items.Count;

    public LJson? this[string key]
    {
        get => TryGetValue(key, out LJson? value) ? value : null;
        set => Set(key, value ?? LNull.Instance);
    }

    public bool ContainsKey(string key)
    {
        foreach (KeyValuePair<string, LJson> item in _items)
        {
            if (string.Equals(item.Key, key, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public bool TryGetValue(string key, out LJson? value)
    {
        foreach (KeyValuePair<string, LJson> item in _items)
        {
            if (string.Equals(item.Key, key, StringComparison.Ordinal))
            {
                value = item.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    public LObject Add(string key, LJson? value)
    {
        Set(key, value ?? LNull.Instance);
        return this;
    }

    public LObject Add(string key, string? value) => Add(key, value is null ? LNull.Instance : new LString(value));
    public LObject Add(string key, bool value) => Add(key, value ? LBool.True : LBool.False);
    public LObject Add(string key, int value) => Add(key, LNumber.FromLong(value));
    public LObject Add(string key, long value) => Add(key, LNumber.FromLong(value));
    public LObject Add(string key, double value) => Add(key, LNumber.FromDouble(value));

    public bool Remove(string key)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (string.Equals(_items[i].Key, key, StringComparison.Ordinal))
            {
                _items.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    internal void Set(string key, LJson value)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (int i = 0; i < _items.Count; i++)
        {
            if (string.Equals(_items[i].Key, key, StringComparison.Ordinal))
            {
                // Python dict assignment to an existing key keeps its original position.
                _items[i] = new KeyValuePair<string, LJson>(key, value);
                return;
            }
        }
        _items.Add(new KeyValuePair<string, LJson>(key, value));
    }

    public override LJson DeepClone()
    {
        var copy = new LObject();
        foreach (KeyValuePair<string, LJson> item in _items)
            copy._items.Add(new KeyValuePair<string, LJson>(item.Key, item.Value.DeepClone()));
        return copy;
    }

    internal override void WriteTo(LegacyJsonWriter writer, bool escapeAscii)
    {
        writer.AppendRaw("{");
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0)
                writer.AppendRaw(",");
            writer.AppendString(_items[i].Key, escapeAscii);
            writer.AppendRaw(":");
            _items[i].Value.WriteTo(writer, escapeAscii);
        }
        writer.AppendRaw("}");
    }
}

internal static class LegacyNumberFormat
{
    public static string PythonFloat(double value)
    {
        if (double.IsNaN(value))
            return "NaN";
        if (double.IsPositiveInfinity(value))
            return "Infinity";
        if (double.IsNegativeInfinity(value))
            return "-Infinity";
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.IndexOfAny(['.', 'e', 'E']) < 0)
            text += ".0";
        return text.Replace('E', 'e');
    }

    public static string MilliDecimal(long milli)
    {
        bool negative = milli < 0;
        ulong abs = negative ? (ulong)(-(milli + 1)) + 1UL : (ulong)milli;
        ulong whole = abs / 1000UL;
        ulong frac = abs % 1000UL;
        string fracText = frac.ToString("D3", CultureInfo.InvariantCulture).TrimEnd('0');
        return (negative ? "-" : "") + whole.ToString(CultureInfo.InvariantCulture) +
               (fracText.Length > 0 ? "." + fracText : "");
    }

    public static string CanonicalDecimal(decimal value)
    {
        string text = value.ToString(CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal))
            text = text.TrimEnd('0').TrimEnd('.');
        return text;
    }
}

internal sealed class LegacyJsonWriter
{
    private readonly StringBuilder _builder = new();
    private readonly bool _escapeAscii;

    public LegacyJsonWriter(bool escapeAscii)
    {
        _escapeAscii = escapeAscii;
    }

    public override string ToString() => _builder.ToString();

    public void AppendRaw(string text) => _builder.Append(text);

    public void AppendString(string value, bool escapeAscii)
    {
        bool ascii = escapeAscii || _escapeAscii;
        _builder.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '"':
                    _builder.Append("\\\"");
                    continue;
                case '\\':
                    _builder.Append("\\\\");
                    continue;
                case '\b':
                    _builder.Append("\\b");
                    continue;
                case '\f':
                    _builder.Append("\\f");
                    continue;
                case '\n':
                    _builder.Append("\\n");
                    continue;
                case '\r':
                    _builder.Append("\\r");
                    continue;
                case '\t':
                    _builder.Append("\\t");
                    continue;
            }

            if (c < 0x20)
            {
                AppendUnicodeEscape(c);
                continue;
            }
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    if (ascii)
                    {
                        AppendUnicodeEscape(c);
                        AppendUnicodeEscape(value[i + 1]);
                    }
                    else
                    {
                        _builder.Append(c);
                        _builder.Append(value[i + 1]);
                    }
                    i++;
                    continue;
                }
                AppendUnicodeEscape(c);
                continue;
            }
            if (char.IsLowSurrogate(c))
            {
                AppendUnicodeEscape(c);
                continue;
            }
            if (ascii && c > 0x7e)
            {
                AppendUnicodeEscape(c);
                continue;
            }
            _builder.Append(c);
        }
        _builder.Append('"');
    }

    private void AppendUnicodeEscape(char c)
    {
        _builder.Append("\\u");
        _builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
    }
}

public sealed class LegacyJsonException : Exception
{
    public LegacyJsonException(string message, int? line = null, bool duplicateKey = false, bool depthExceeded = false)
        : base(message)
    {
        Line = line;
        IsDuplicateKey = duplicateKey;
        IsDepthExceeded = depthExceeded;
    }

    public int? Line { get; }
    public bool IsDuplicateKey { get; }
    public bool IsDepthExceeded { get; }
}

public static class LegacyJson
{
    private const int ParserDepthGuard = 512;

    public static LJson Parse(byte[] utf8, bool rejectDuplicateKeys = false, bool allowNonFiniteConstants = false)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(utf8);
        }
        catch (DecoderFallbackException)
        {
            throw new LegacyJsonException("invalid UTF-8");
        }
        return Parse(text, rejectDuplicateKeys, allowNonFiniteConstants);
    }

    public static LJson Parse(string text, bool rejectDuplicateKeys = false, bool allowNonFiniteConstants = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parser = new Parser(text, rejectDuplicateKeys, allowNonFiniteConstants);
        return parser.ParseDocument();
    }

    public static string Serialize(LJson value) => Serialize(value, escapeAscii: false);

    public static string Serialize(LJson value, bool escapeAscii)
    {
        ArgumentNullException.ThrowIfNull(value);
        var writer = new LegacyJsonWriter(escapeAscii);
        value.WriteTo(writer, escapeAscii);
        return writer.ToString();
    }

    public static byte[] SerializeUtf8(LJson value)
    {
        string text = Serialize(value, escapeAscii: false);
        return new UTF8Encoding(false, true).GetBytes(text);
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly bool _rejectDuplicateKeys;
        private readonly bool _allowNonFiniteConstants;
        private int _pos;

        public Parser(string text, bool rejectDuplicateKeys, bool allowNonFiniteConstants)
        {
            _text = text;
            _rejectDuplicateKeys = rejectDuplicateKeys;
            _allowNonFiniteConstants = allowNonFiniteConstants;
        }

        public LJson ParseDocument()
        {
            SkipWhitespace();
            if (_pos >= _text.Length)
                throw Error("empty JSON document");
            LJson value = ParseValue(0);
            SkipWhitespace();
            if (_pos != _text.Length)
                throw Error("trailing data after JSON value");
            return value;
        }

        private LJson ParseValue(int depth)
        {
            SkipWhitespace();
            if (_pos >= _text.Length)
                throw Error("unexpected end of JSON");

            char c = _text[_pos];
            if (c == '{')
                return ParseObject(depth, "{}");
            if (c == '[')
                return ParseArray(depth);
            if (c == '"')
                return new LString(ParseString());
            if (c == 't')
            {
                MatchLiteral("true");
                return LBool.True;
            }
            if (c == 'f')
            {
                MatchLiteral("false");
                return LBool.False;
            }
            if (c == 'n')
            {
                MatchLiteral("null");
                return LNull.Instance;
            }
            if (_allowNonFiniteConstants)
            {
                if (StartsWith("NaN") && IsConstantBoundary(_pos + 3))
                {
                    _pos += 3;
                    return LNumber.NonFinite("NaN", double.NaN);
                }
                if (StartsWith("Infinity") && IsConstantBoundary(_pos + 8))
                {
                    _pos += 8;
                    return LNumber.NonFinite("Infinity", double.PositiveInfinity);
                }
                if (StartsWith("-Infinity") && IsConstantBoundary(_pos + 9))
                {
                    _pos += 9;
                    return LNumber.NonFinite("-Infinity", double.NegativeInfinity);
                }
            }

            if (c == '-' || (c >= '0' && c <= '9'))
                return ParseNumber();
            throw Error("invalid JSON value");
        }

        private LObject ParseObject(int depth, string _)
        {
            int nextDepth = depth + 1;
            if (nextDepth > ParserDepthGuard)
                throw DepthError();
            _pos++;
            var obj = new LObject();
            SkipWhitespace();
            if (TryConsume('}'))
                return obj;
            while (true)
            {
                SkipWhitespace();
                if (_pos >= _text.Length || _text[_pos] != '"')
                    throw Error("object key must be a string");
                string key = ParseString();
                SkipWhitespace();
                if (!TryConsume(':'))
                    throw Error("expected ':' after object key");
                LJson value = ParseValue(nextDepth);
                if (_rejectDuplicateKeys && obj.ContainsKey(key))
                {
                    throw new LegacyJsonException("duplicate object key", CurrentLine(), duplicateKey: true);
                }
                obj.Set(key, value);
                SkipWhitespace();
                if (TryConsume(','))
                {
                    SkipWhitespace();
                    if (_pos < _text.Length && _text[_pos] == '}')
                        throw Error("trailing comma in object");
                    continue;
                }
                if (TryConsume('}'))
                    return obj;
                throw Error("expected ',' or '}' in object");
            }
        }

        private LArray ParseArray(int depth)
        {
            int nextDepth = depth + 1;
            if (nextDepth > ParserDepthGuard)
                throw DepthError();
            _pos++;
            var arr = new LArray();
            SkipWhitespace();
            if (TryConsume(']'))
                return arr;
            while (true)
            {
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == ']')
                    throw Error("trailing comma in array");
                arr.Add(ParseValue(nextDepth));
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume(']'))
                    return arr;
                throw Error("expected ',' or ']' in array");
            }
        }

        private string ParseString()
        {
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _text.Length)
            {
                char c = _text[_pos++];
                if (c == '"')
                    return sb.ToString();
                if (c == '\\')
                {
                    if (_pos >= _text.Length)
                        throw Error("unterminated string escape");
                    char esc = _text[_pos++];
                    switch (esc)
                    {
                        case '"':
                            sb.Append('"');
                            break;
                        case '\\':
                            sb.Append('\\');
                            break;
                        case '/':
                            sb.Append('/');
                            break;
                        case 'b':
                            sb.Append('\b');
                            break;
                        case 'f':
                            sb.Append('\f');
                            break;
                        case 'n':
                            sb.Append('\n');
                            break;
                        case 'r':
                            sb.Append('\r');
                            break;
                        case 't':
                            sb.Append('\t');
                            break;
                        case 'u':
                        {
                            if (_pos + 4 > _text.Length)
                                throw Error("invalid unicode escape");
                            int code = 0;
                            for (int i = 0; i < 4; i++)
                            {
                                int digit = HexValue(_text[_pos++]);
                                if (digit < 0)
                                    throw Error("invalid unicode escape");
                                code = (code << 4) | digit;
                            }
                            sb.Append((char)code);
                            break;
                        }
                        default:
                            throw Error("invalid string escape");
                    }
                    continue;
                }
                if (c < 0x20)
                    throw Error("unescaped control character in string");
                sb.Append(c);
            }
            throw Error("unterminated string");
        }

        private LNumber ParseNumber()
        {
            int start = _pos;
            if (_text[_pos] == '-')
                _pos++;
            if (_pos >= _text.Length)
                throw Error("invalid number");
            if (_text[_pos] == '0')
            {
                _pos++;
                if (_pos < _text.Length && IsDigit(_text[_pos]))
                    throw Error("leading zero in number");
            }
            else if (_text[_pos] >= '1' && _text[_pos] <= '9')
            {
                _pos++;
                while (_pos < _text.Length && IsDigit(_text[_pos]))
                    _pos++;
            }
            else
            {
                throw Error("invalid number");
            }

            bool isInteger = true;
            if (_pos < _text.Length && _text[_pos] == '.')
            {
                isInteger = false;
                _pos++;
                int digits = _pos;
                while (_pos < _text.Length && IsDigit(_text[_pos]))
                    _pos++;
                if (_pos == digits)
                    throw Error("invalid fractional number");
            }
            if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                isInteger = false;
                _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-'))
                    _pos++;
                int digits = _pos;
                while (_pos < _text.Length && IsDigit(_text[_pos]))
                    _pos++;
                if (_pos == digits)
                    throw Error("invalid exponent");
            }
            return LNumber.FromRaw(_text[start.._pos], isInteger);
        }

        private void MatchLiteral(string literal)
        {
            if (_pos + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
            {
                throw Error("invalid JSON literal");
            }
            _pos += literal.Length;
        }

        private bool StartsWith(string value) =>
            _pos + value.Length <= _text.Length &&
            string.CompareOrdinal(_text, _pos, value, 0, value.Length) == 0;

        private bool IsConstantBoundary(int index)
        {
            if (index >= _text.Length)
                return true;
            char c = _text[index];
            return c is ' ' or '\t' or '\n' or '\r' or ',' or ']' or '}';
        }

        private bool TryConsume(char expected)
        {
            if (_pos < _text.Length && _text[_pos] == expected)
            {
                _pos++;
                return true;
            }
            return false;
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c is not (' ' or '\t' or '\n' or '\r'))
                    break;
                _pos++;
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

        private int CurrentLine()
        {
            int line = 1;
            for (int i = 0; i < _pos && i < _text.Length; i++)
            {
                if (_text[i] == '\n')
                    line++;
            }
            return line;
        }

        private LegacyJsonException Error(string message) => new(message, CurrentLine());

        private LegacyJsonException DepthError() => new("JSON nesting exceeds parser guard", CurrentLine(), depthExceeded: true);
    }
}
