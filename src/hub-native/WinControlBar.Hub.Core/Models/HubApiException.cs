namespace WinControlBar.Hub.Core.Models;

/// <summary>
/// A stable, client-visible Hub error. The wire mapping is
/// <c>{"error":{"code":"...","message":"...","path":"..."}}</c>.
/// </summary>
public sealed class HubApiException : Exception
{
    public HubApiException(
        int status,
        string code,
        string message,
        string? path = null,
        IReadOnlyDictionary<string, object?>? extra = null)
        : base(message)
    {
        Status = status;
        Code = code;
        Path = path;
        Extra = extra ?? new Dictionary<string, object?>();
    }

    public int Status { get; }
    public string Code { get; }
    public string? Path { get; }
    public IReadOnlyDictionary<string, object?> Extra { get; }

    public static HubApiException Validation(string code, string? path = null, string? message = null) =>
        new(422, code, message ?? code, path);

    public static HubApiException BadRequest(string code, string? message = null) =>
        new(400, code, message ?? code);

    public static HubApiException NotFound(string code, string? message = null) =>
        new(404, code, message ?? code);

    public static HubApiException Conflict(
        string code,
        string? message = null,
        IReadOnlyDictionary<string, object?>? extra = null) =>
        new(409, code, message ?? code, null, extra);
}
