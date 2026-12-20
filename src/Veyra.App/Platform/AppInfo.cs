using System.Reflection;

namespace Veyra.App.Platform;

internal static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.1.0";

    /// <summary>CI stamps the run number via -p:VeyraBuild=N; local builds send none.</summary>
    public static string? Build { get; } =
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "VeyraBuild")?.Value;

    public static string Channel => Build is null ? "dev" : "beta";
}

internal static class AppPaths
{
    public static string Data { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veyra"));

    public static string Cache { get; } = Ensure(Path.Combine(Data, "Cache"));

    public static string Logs { get; } = Ensure(Path.Combine(Data, "Logs"));

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}

internal static class Diagnostics
{
    private static readonly object Lock = new();

    public static void Log(string message)
    {
        try
        {
            lock (Lock)
            {
                File.AppendAllText(Path.Combine(AppPaths.Logs, "veyra.log"),
                    $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
        }
    }
}
