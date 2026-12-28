using WinControlBar.Hub.Core.Contracts;

namespace WinControlBar.Hub.Core.Legacy;

/// <summary>
/// Frozen legacy v2 API error. Wire shape matches Python deckhub2 ApiError:
/// {"error":{"code":"...","message":"...", ...extra}} with null extras omitted.
/// </summary>
public sealed class LegacyApiException : Exception
{
    public LegacyApiException(int status, string code, string message, params (string Key, object? Value)[] extra)
        : base(message)
    {
        Status = status;
        Code = code;
        var list = new List<KeyValuePair<string, object?>>();
        if (extra is not null)
        {
            foreach ((string key, object? value) in extra)
            {
                if (value is not null)
                    list.Add(new KeyValuePair<string, object?>(key, value));
            }
        }
        Extra = list;
    }

    public int Status { get; }
    public string Code { get; }
    public IReadOnlyList<KeyValuePair<string, object?>> Extra { get; }
}

public static class LegacyHttp
{
    public const string JsonContentType = "application/json; charset=utf-8";
    public const string GateForbiddenCode = "legacy_provider_publish_forbidden";

    public static HubHttpResponse Json(
        int status,
        LJson body,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        byte[] bytes = LegacyJson.SerializeUtf8(body);
        return Raw(status, bytes, extraHeaders);
    }

    public static HubHttpResponse Raw(
        int status,
        byte[] bytes,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = JsonContentType,
            ["Cache-Control"] = "no-store",
            ["X-Content-Type-Options"] = "nosniff",
        };
        if (extraHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in extraHeaders)
                headers[kv.Key] = kv.Value;
        }
        return new HubHttpResponse(status, bytes, headers);
    }

    public static HubHttpResponse Error(LegacyApiException error)
    {
        var err = new LObject();
        err.Add("code", error.Code);
        err.Add("message", error.Message);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, object?> kv in error.Extra)
        {
            if (string.Equals(kv.Key, "allow", StringComparison.Ordinal))
            {
                headers["Allow"] = kv.Value?.ToString() ?? "";
                continue;
            }
            if (string.Equals(kv.Key, "retry_after", StringComparison.Ordinal))
                headers["Retry-After"] = "1";
            err.Add(kv.Key, ToJsonValue(kv.Value));
        }
        var body = new LObject().Add("error", err);
        return Json(error.Status, body, headers);
    }

    public static HubHttpResponse GateForbidden() =>
        Error(new LegacyApiException(403, GateForbiddenCode, "legacy provider publishing is disabled"));

    public static LJson ToJsonValue(object? value)
    {
        return value switch
        {
            null => LNull.Instance,
            LJson json => json,
            string s => new LString(s),
            bool b => b ? LBool.True : LBool.False,
            int i => LNumber.FromLong(i),
            long l => LNumber.FromLong(l),
            double d => LNumber.FromDouble(d),
            _ => new LString(value.ToString() ?? ""),
        };
    }
}

internal static class LegacyHeaderUtil
{
    public static string? Get(IReadOnlyDictionary<string, string>? headers, string name)
    {
        if (headers is null)
            return null;
        if (headers.TryGetValue(name, out string? direct))
            return direct;
        foreach (KeyValuePair<string, string> kv in headers)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    public static bool IsJsonContentType(string? contentType)
    {
        if (contentType is null)
            return false;
        int semi = contentType.IndexOf(';', StringComparison.Ordinal);
        string mediaType = (semi >= 0 ? contentType[..semi] : contentType).Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }
}
