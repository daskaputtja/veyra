using System.Text;
using System.Text.RegularExpressions;

namespace Veyra.Core.Http;

/// <summary>
/// How this install identifies itself to a Silo server (the <c>X-Silo-*</c> headers and
/// User-Agent). The product is "Veyra": Silo's trademark policy reserves "Silo" for official clients.
/// </summary>
public sealed partial record ClientIdentity
{
    public const string ProductName = "Veyra";

    public ClientIdentity(string deviceId, string deviceName, string version, string osVersion, string? build = null, string channel = "dev")
    {
        if (!DeviceIdPattern().IsMatch(deviceId))
        {
            throw new ArgumentException("Device id must be 1-128 characters of [A-Za-z0-9._:-].", nameof(deviceId));
        }

        DeviceId = deviceId;
        DeviceName = Clamp(string.IsNullOrWhiteSpace(deviceName) ? "Windows PC" : deviceName.Trim(), 120);
        Version = Clamp(version, 64);
        OsVersion = osVersion;
        Build = string.IsNullOrWhiteSpace(build) || build == "0" ? null : Clamp(build, 64);
        Channel = Clamp(channel, 32);
    }

    /// <summary>Stable per-install id, generated once and persisted.</summary>
    public string DeviceId { get; }

    public string DeviceName { get; }

    public string Version { get; }

    public string OsVersion { get; }

    public string? Build { get; }

    /// <summary><c>release</c>, <c>beta</c>, <c>sideload</c> or <c>dev</c>.</summary>
    public string Channel { get; }

    /// <summary>The server's closed client-family enum; Windows is a desktop client.</summary>
    public static string ClientFamily => "desktop";

    public static string Platform => "windows";

    /// <summary>Product-only User-Agent for any origin other than the trusted server.</summary>
    public static string AnonymousUserAgent => ProductName;

    /// <summary>e.g. <c>Veyra/0.1.0 (build 12; release; Windows 10.0.26100; Living-room PC)</c>.</summary>
    public string UserAgent
    {
        get
        {
            var comment = new List<string>();
            if (Build is not null)
            {
                comment.Add($"build {Build}");
            }

            comment.Add(Channel);
            comment.Add($"Windows {OsVersion}");
            comment.Add(DeviceName);
            return $"{ProductName}/{SanitizeToken(Version)} ({string.Join("; ", comment.Select(SanitizeComment))})";
        }
    }

    /// <summary>Headers sent on every request to the trusted server origin (never to other origins).</summary>
    public IEnumerable<KeyValuePair<string, string>> ServerHeaders()
    {
        yield return new("X-Silo-Device-Id", DeviceId);
        yield return new("X-Silo-Device-Name", DeviceName);
        yield return new("X-Silo-Device-Platform", Platform);
        yield return new("X-Silo-Client", ProductName);
        yield return new("X-Silo-Client-Version", Version);
        if (Build is not null)
        {
            yield return new("X-Silo-Client-Build", Build);
        }

        yield return new("X-Silo-Client-Channel", Channel);
        yield return new("X-Silo-Client-Family", ClientFamily);
    }

    public static string NewDeviceId() => "veyra-" + Guid.NewGuid().ToString("N");

    private static string Clamp(string value, int max) => value.Length <= max ? value : value[..max];

    private static string SanitizeToken(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '_' or '-' ? c : '-');
        }

        return sb.Length == 0 ? "0" : sb.ToString();
    }

    private static string SanitizeComment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            sb.Append(c is >= ' ' and <= '~' and not '(' and not ')' and not ';' and not '\\' ? c : ' ');
        }

        return sb.ToString().Trim();
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}$")]
    private static partial Regex DeviceIdPattern();
}
