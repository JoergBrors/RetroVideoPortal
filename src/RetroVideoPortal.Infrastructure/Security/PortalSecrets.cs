using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Infrastructure.Security;

public sealed class PortalSecrets
{
    private readonly byte[] _hmacKey;

    public PortalSecrets(IConfiguration configuration, string contentRootPath)
    {
        var configured = configuration["Security:CodeHmacKey"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            _hmacKey = Convert.FromBase64String(configured);
            if (_hmacKey.Length < 32) throw new InvalidOperationException("Security:CodeHmacKey muss mindestens 256 Bit enthalten.");
            return;
        }
        var root = configuration["DataDirectory"] ?? Path.Combine(contentRootPath, "data");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "code-hmac.key");
        if (!File.Exists(path))
        {
            var generated = RandomNumberGenerator.GetBytes(32);
            try { File.WriteAllBytes(path, generated); }
            catch (IOException) when (File.Exists(path)) { }
        }
        _hmacKey = File.ReadAllBytes(path);
        if (_hmacKey.Length < 32) throw new InvalidOperationException("Der persistierte Code-HMAC-Schlüssel ist ungültig.");
    }

    public string NewAccessToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public string HashAccessToken(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    public string NewCode() => RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string HashCode(string code) => Convert.ToHexString(HMACSHA256.HashData(_hmacKey, System.Text.Encoding.UTF8.GetBytes(code))).ToLowerInvariant();
}
