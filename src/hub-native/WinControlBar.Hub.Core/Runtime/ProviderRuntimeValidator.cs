using System.Text.Json;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Strict, closed-set validation for the Provider runtime management routes.
/// Error codes are fixed contract values; messages never echo supplied paths,
/// arguments or other input.
/// </summary>
public static class ProviderRuntimeValidator
{
    public const int MaxBodyBytes = 256 * 1024;
    private const int MaxDepth = 8;

    public static void ValidateProviderId(string? providerId)
    {
        if (!ProviderRuntimeRules.IsValidProviderId(providerId))
            throw new HubApiException(422, "invalid_provider_id", "provider id is invalid");
    }

    public static ProviderRuntimePut ParsePut(string providerId, byte[] rawBody)
    {
        ArgumentNullException.ThrowIfNull(rawBody);
        ValidateProviderId(providerId);

        using JsonDocument document = StrictJson.Parse(
            rawBody, MaxBodyBytes, MaxDepth, "payload_too_large", 413);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw Field("invalid_type", "$", "body must be a JSON object");

        bool hasProgram = false;
        bool hasSha256 = false;
        string program = "";
        string sha256 = "";
        IReadOnlyList<string> arguments = Array.Empty<string>();
        string? workingDirectory = null;
        string? version = null;

        foreach (JsonProperty property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "program":
                {
                    string value = ExpectString(property.Value, "$.program");
                    if (!ProviderRuntimeRules.TryNormalizeProgramPath(value, out string normalized))
                        throw Field("invalid_program", "$.program", "program must be an absolute executable path");
                    program = normalized;
                    hasProgram = true;
                    break;
                }
                case "sha256":
                {
                    string value = ExpectString(property.Value, "$.sha256");
                    if (!ProviderRuntimeRules.IsLowerHexSha256(value))
                        throw Field("invalid_sha256", "$.sha256", "sha256 must be 64 lowercase hex characters");
                    sha256 = value;
                    hasSha256 = true;
                    break;
                }
                case "arguments":
                {
                    if (property.Value.ValueKind != JsonValueKind.Array)
                        throw Field("invalid_type", "$.arguments", "arguments must be an array of strings");
                    var rawArguments = new List<string>(property.Value.GetArrayLength());
                    int index = 0;
                    foreach (JsonElement element in property.Value.EnumerateArray())
                    {
                        if (element.ValueKind != JsonValueKind.String)
                            throw Field("invalid_type", "$.arguments[" + index + "]", "argument must be a string");
                        rawArguments.Add(element.GetString() ?? "");
                        index++;
                    }
                    if (!ProviderRuntimeRules.TryValidateArguments(rawArguments, out IReadOnlyList<string> normalized))
                    {
                        throw Field(
                            "invalid_arguments",
                            "$.arguments",
                            "arguments exceed their limits or contain forbidden characters/reserved flags");
                    }
                    arguments = normalized;
                    break;
                }
                case "workingDirectory":
                {
                    string value = ExpectString(property.Value, "$.workingDirectory");
                    if (!ProviderRuntimeRules.TryNormalizeWorkingDirectory(value, out string? normalized) ||
                        normalized is null)
                    {
                        throw Field(
                            "invalid_working_directory",
                            "$.workingDirectory",
                            "workingDirectory must be an absolute path");
                    }
                    workingDirectory = normalized;
                    break;
                }
                case "version":
                {
                    string value = ExpectString(property.Value, "$.version");
                    if (!ProviderRuntimeRules.TryValidateVersion(value, out string? normalized) || normalized is null)
                        throw Field("invalid_version", "$.version", "version is outside the allowed limits");
                    version = normalized;
                    break;
                }
                default:
                    throw Field("unknown_field", "$." + property.Name, "unknown field");
            }
        }

        if (!hasProgram)
            throw Field("missing_field", "$.program", "program is required");
        if (!hasSha256)
            throw Field("missing_field", "$.sha256", "sha256 is required");

        return new ProviderRuntimePut(
            providerId, program, arguments, workingDirectory, version, sha256);
    }

    /// <summary>Retry accepts an empty body or exactly <c>{}</c>.</summary>
    public static void ValidateRetryBody(byte[] rawBody)
    {
        ArgumentNullException.ThrowIfNull(rawBody);
        if (rawBody.Length == 0) return;

        using JsonDocument document = StrictJson.Parse(
            rawBody, MaxBodyBytes, MaxDepth, "payload_too_large", 413);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw Field("invalid_type", "$", "body must be an empty JSON object");
        foreach (JsonProperty property in root.EnumerateObject())
            throw Field("unknown_field", "$." + property.Name, "retry body must be empty");
    }

    private static string ExpectString(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw Field("invalid_type", path, "field must be a string");
        return value.GetString() ?? "";
    }

    private static HubApiException Field(string code, string path, string message) =>
        new(422, code, message, path);
}
