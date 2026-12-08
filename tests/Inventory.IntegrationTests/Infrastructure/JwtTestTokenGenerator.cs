using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Inventory.IntegrationTests.Infrastructure;

public sealed class JwtTestTokenGenerator : IDisposable
{
    public const string DefaultIssuer = "wallet-api";
    public const string DefaultAudience = "portfolio";

    private readonly RSA _rsa;
    private readonly JwtSecurityTokenHandler _handler = new();

    public JwtTestTokenGenerator()
    {
        _rsa = RSA.Create(2048);
        PublicKeyPem = _rsa.ExportSubjectPublicKeyInfoPem();
    }

    public string PublicKeyPem { get; }

    public string CreateValidToken(Guid userId, params string[] roles) =>
        CreateToken(userId, roles);

    public string CreateExpiredToken(Guid userId, params string[] roles)
    {
        var now = DateTimeOffset.UtcNow;
        return CreateToken(
            userId,
            roles,
            notBefore: now.AddMinutes(-10),
            expiresAt: now.AddMinutes(-5));
    }

    public string CreateWrongIssuerToken(Guid userId, params string[] roles) =>
        CreateToken(userId, roles, issuer: "wrong-issuer");

    public string CreateWrongAudienceToken(Guid userId, params string[] roles) =>
        CreateToken(userId, roles, audience: "wrong-audience");

    public string CreateInvalidSignatureToken(Guid userId, params string[] roles)
    {
        using var untrustedRsa = RSA.Create(2048);
        return CreateToken(userId, roles, signingRsa: untrustedRsa);
    }

    public string CreateToken(
        Guid userId,
        IEnumerable<string> roles,
        string issuer = DefaultIssuer,
        string audience = DefaultAudience,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? expiresAt = null,
        RSA? signingRsa = null)
    {
        var now = DateTimeOffset.UtcNow;
        var effectiveNotBefore = notBefore ?? now.AddSeconds(-5);
        var effectiveExpires = expiresAt ?? now.AddMinutes(15);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString("D")),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("D")),
        };

        foreach (var role in roles)
        {
            claims.Add(new Claim("roles", role));
        }

        var key = new RsaSecurityKey(signingRsa ?? _rsa);
        var credentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        {
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            notBefore: effectiveNotBefore.UtcDateTime,
            expires: effectiveExpires.UtcDateTime,
            signingCredentials: credentials);

        return _handler.WriteToken(token);
    }

    public void Dispose()
    {
        _rsa.Dispose();
    }
}
