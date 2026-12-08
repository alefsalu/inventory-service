using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Inventory.Api.Middleware;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Inventory.Api.Auth;

public static class JwtConfiguration
{
    public const string DefaultIssuer = "wallet-api";
    public const string DefaultAudience = "portfolio";
    public const string DefaultPublicKeyPath = "./keys/public.pem";

    public static IServiceCollection AddJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var issuer = configuration["JWT_ISSUER"];
        if (string.IsNullOrWhiteSpace(issuer))
        {
            issuer = configuration["Jwt:Issuer"];
        }

        if (string.IsNullOrWhiteSpace(issuer))
        {
            issuer = DefaultIssuer;
        }

        var audience = configuration["JWT_AUDIENCE"];
        if (string.IsNullOrWhiteSpace(audience))
        {
            audience = configuration["Jwt:Audience"];
        }

        if (string.IsNullOrWhiteSpace(audience))
        {
            audience = DefaultAudience;
        }

        var rsa = LoadRsaPublicKey(configuration);
        var signingKey = new RsaSecurityKey(rsa);

        services.AddSingleton(rsa);

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = signingKey,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "sub",
                    RoleClaimType = ClaimTypes.Role,
                };

                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (context.Principal?.Identity is ClaimsIdentity identity)
                        {
                            MapRolesToRoleClaims(identity);
                        }

                        return Task.CompletedTask;
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        var detail = string.IsNullOrWhiteSpace(context.ErrorDescription)
                            ? "Authentication is required to access this resource."
                            : context.ErrorDescription;

                        await ProblemDetailsWriter.WriteAsync(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            "UNAUTHORIZED",
                            "Unauthorized",
                            detail);
                    },
                    OnForbidden = async context =>
                    {
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        await ProblemDetailsWriter.WriteAsync(
                            context.HttpContext,
                            StatusCodes.Status403Forbidden,
                            "FORBIDDEN",
                            "Forbidden",
                            "You do not have permission to perform this action.");
                    },
                };
            });

        services.AddAuthorization();

        return services;
    }

    private static RSA LoadRsaPublicKey(IConfiguration configuration)
    {
        var pemContent = configuration["Jwt:PublicKeyPem"];

        if (string.IsNullOrWhiteSpace(pemContent))
        {
            var keyPath = configuration["JWT_PUBLIC_KEY_PATH"];
            if (string.IsNullOrWhiteSpace(keyPath))
            {
                keyPath = configuration["Jwt:PublicKeyPath"];
            }

            if (string.IsNullOrWhiteSpace(keyPath))
            {
                keyPath = DefaultPublicKeyPath;
            }

            if (!File.Exists(keyPath))
            {
                throw new FileNotFoundException(
                    $"JWT RSA public key file not found at '{keyPath}'. Set JWT_PUBLIC_KEY_PATH or run 'make keys'.",
                    keyPath);
            }

            pemContent = File.ReadAllText(keyPath);
        }

        var rsa = RSA.Create();
        rsa.ImportFromPem(pemContent);
        return rsa;
    }

    private static void MapRolesToRoleClaims(ClaimsIdentity identity)
    {
        var existingRoles = new HashSet<string>(
            identity.FindAll(ClaimTypes.Role).Select(c => c.Value),
            StringComparer.OrdinalIgnoreCase);

        var rawRoleClaims = identity.Claims
            .Where(c => string.Equals(c.Type, "roles", StringComparison.Ordinal)
                || string.Equals(c.Type, "role", StringComparison.Ordinal))
            .ToList();

        foreach (var claim in rawRoleClaims)
        {
            var value = claim.Value.Trim();
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (value.StartsWith('['))
            {
                try
                {
                    var roles = JsonSerializer.Deserialize<string[]>(value);
                    if (roles is not null)
                    {
                        foreach (var role in roles)
                        {
                            AddRoleIfMissing(identity, existingRoles, role);
                        }
                    }
                }
                catch (JsonException)
                {
                    AddRoleIfMissing(identity, existingRoles, value);
                }
            }
            else
            {
                AddRoleIfMissing(identity, existingRoles, value);
            }
        }
    }

    private static void AddRoleIfMissing(ClaimsIdentity identity, HashSet<string> existingRoles, string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return;
        }

        var trimmed = role.Trim();
        if (existingRoles.Add(trimmed))
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, trimmed));
        }
    }
}
