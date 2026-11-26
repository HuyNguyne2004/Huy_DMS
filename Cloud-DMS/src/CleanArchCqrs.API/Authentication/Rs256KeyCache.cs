using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace CleanArchCqrs.API.Authentication;

/// <summary>
/// Singleton cache that loads RS256 public keys from PEM files once at startup.
/// Re-loading is triggered only when the file set changes (key rotation).
/// Throws <see cref="InvalidOperationException"/> at startup if any configured key path is missing.
/// </summary>
public sealed class Rs256KeyCache : IDisposable
{
    // path → RSA instance (never disposed until cache is replaced or service stops)
    private volatile IReadOnlyDictionary<string, RSA> _keys;

    public Rs256KeyCache(GatewayIdentityOptions options)
    {
        _keys = Load(options.SigningKeyPaths);
    }

    /// <summary>
    /// Returns all cached RSA keys.
    /// </summary>
    public IReadOnlyDictionary<string, RSA> Keys => _keys;

    /// <summary>
    /// Reloads keys from disk (call on file-change notification / key rotation).
    /// </summary>
    public void Reload(string[] paths)
    {
        var old = _keys;
        _keys = Load(paths);
        // Dispose old keys after replacing (best-effort; active requests hold short-term refs)
        foreach (var rsa in old.Values)
            rsa.Dispose();
    }

    private static IReadOnlyDictionary<string, RSA> Load(string[] paths)
    {
        if (paths.Length == 0)
            throw new InvalidOperationException("No RS256 signing key paths configured for gateway tokens.");

        var result = new Dictionary<string, RSA>(paths.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var targetPath = File.Exists(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
            if (!File.Exists(targetPath))
                throw new InvalidOperationException(
                    $"RS256 signing key file not found: '{path}'. Refusing to start without trusted keys.");

            var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(targetPath));
            result[path] = rsa;
        }

        return result;
    }

    public void Dispose()
    {
        foreach (var rsa in _keys.Values)
            rsa.Dispose();
    }
}
