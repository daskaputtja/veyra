using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Veyra.Core.Http;
using Veyra.Presentation.Services;

namespace Veyra.App.Platform;

/// <summary>Tokens encrypted with DPAPI for the current Windows user, one file per key.</summary>
internal sealed class DpapiSecretStore(string root) : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Veyra.Secrets.v1");
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(root, "Secrets")).FullName;

    public string? Read(string key)
    {
        string path = PathFor(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public void Write(string key, string? value)
    {
        string path = PathFor(key);
        if (value is null)
        {
            File.Delete(path);
            return;
        }

        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    private string PathFor(string key) =>
        Path.Combine(_dir, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".bin");
}

internal sealed class JsonSettingsStore(string root) : ISettingsStore
{
    public T? Read<T>(string name)
        where T : class
    {
        string path = Path.Combine(root, name + ".json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), SiloJson.Options) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Write<T>(string name, T value)
        where T : class
    {
        string path = Path.Combine(root, name + ".json");
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, SiloJson.Options));
        File.Move(temp, path, overwrite: true);
    }
}

internal sealed class UiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public void Post(Action action)
    {
        if (queue.HasThreadAccess)
        {
            action();
        }
        else
        {
            queue.TryEnqueue(() => action());
        }
    }
}
