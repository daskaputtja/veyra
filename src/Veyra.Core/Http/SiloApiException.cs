using System.Net;
using System.Text.Json.Serialization;

namespace Veyra.Core.Http;

/// <summary>RFC 9457 Problem Details as Silo sends them.</summary>
public sealed record SiloProblem
{
    public string? Type { get; init; }

    public string? Title { get; init; }

    public int? Status { get; init; }

    public string? Detail { get; init; }

    public string? Instance { get; init; }

    public IReadOnlyList<SiloProblemError>? Errors { get; init; }

    public string? Reason { get; init; }

    /// <summary>The stable machine code: the last path segment of <see cref="Type"/>.</summary>
    [JsonIgnore]
    public string Code
    {
        get
        {
            string? type = Type?.TrimEnd('/');
            if (string.IsNullOrEmpty(type))
            {
                return string.Empty;
            }

            int slash = type.LastIndexOf('/');
            return slash >= 0 ? type[(slash + 1)..] : type;
        }
    }
}

public sealed record SiloProblemError(string? Location, string? Code, string? Detail);

/// <summary>Well-known Problem codes the client acts on.</summary>
public static class ProblemCodes
{
    public const string InvalidToken = "invalid_token";
    public const string SessionExpired = "session_expired";
    public const string TokenRefreshRequired = "token_refresh_required";
    public const string AuthenticationRequired = "authentication_required";
    public const string ProfileVerificationRequired = "profile_verification_required";
    public const string PasswordChangeRequired = "password_change_required";
    public const string RateLimited = "rate_limited";
    public const string DependencyUnavailable = "dependency_unavailable";
    public const string ProviderUnavailable = "provider_unavailable";
    public const string InvalidCursor = "invalid_cursor";
    public const string ValidationFailed = "validation_failed";
    public const string NotFound = "not_found";
    public const string ClientUpgradeRequired = "client_upgrade_required";
    public const string JellyfinCompatEndpoint = "jellyfin_compat_endpoint";
    public const string CapabilityUnsupported = "capability_unsupported";
    public const string PermissionDenied = "permission_denied";
}

/// <summary>A non-success answer from a Silo server, or a client-side protocol failure.</summary>
public sealed class SiloApiException : Exception
{
    public SiloApiException(HttpStatusCode status, SiloProblem? problem, TimeSpan? retryAfter = null)
        : base(BuildMessage(status, problem))
    {
        Status = status;
        Problem = problem;
        RetryAfter = retryAfter;
    }

    public SiloApiException(string code, string message)
        : base(message)
    {
        Status = 0;
        Problem = new SiloProblem { Type = code, Detail = message };
    }

    public SiloApiException()
        : this("unknown", "The server request failed.")
    {
    }

    public SiloApiException(string message)
        : this("unknown", message)
    {
    }

    public SiloApiException(string message, Exception innerException)
        : base(message, innerException)
    {
        Status = 0;
        Problem = new SiloProblem { Type = "unknown", Detail = message };
    }

    public HttpStatusCode Status { get; }

    public SiloProblem? Problem { get; }

    public TimeSpan? RetryAfter { get; }

    public string Code => Problem?.Code ?? string.Empty;

    /// <summary>Text fit to show a user: the server's safe English detail, or a generic line by status.</summary>
    public string UserMessage => Code switch
    {
        ProblemCodes.PasswordChangeRequired => "Choose a new password to continue.",
        ProblemCodes.ClientUpgradeRequired => "This server needs a newer version of Veyra.",
        ProblemCodes.RateLimited when RetryAfter is { } wait =>
            $"Too many attempts. Try again in {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} minute(s).",
        ProblemCodes.ValidationFailed when Problem?.Errors is { Count: > 0 } errors =>
            string.Join("; ", errors.Select(e => $"{e.Location}: {e.Detail ?? e.Code}")),
        _ when !string.IsNullOrWhiteSpace(Problem?.Detail) => Problem!.Detail!,
        _ => GenericMessage(Status),
    };

    private static string BuildMessage(HttpStatusCode status, SiloProblem? problem) =>
        $"Silo API {(int)status} {problem?.Code}: {problem?.Detail ?? GenericMessage(status)}" +
        (problem?.Errors is { Count: > 0 } errors ? " [" + string.Join("; ", errors.Select(e => $"{e.Location} {e.Code}: {e.Detail}")) + "]" : string.Empty);

    private static string GenericMessage(HttpStatusCode status) => (int)status switch
    {
        401 => "Your session has ended. Sign in again.",
        403 => "You don't have access to this.",
        404 => "That item couldn't be found.",
        408 => "The server took too long to answer.",
        429 => "Too many requests. Try again shortly.",
        >= 500 => "The server had a problem. Try again shortly.",
        _ => "Something went wrong talking to the server.",
    };
}
