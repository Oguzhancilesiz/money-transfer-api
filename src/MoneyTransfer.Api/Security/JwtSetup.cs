using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace MoneyTransfer.Api.Security;

public static class Roles
{
    public const string Customer = "customer";
    public const string Teller = "teller";
    public const string Auditor = "auditor";

    public static readonly string[] All = [Customer, Teller, Auditor];
}

public sealed record JwtSettings(string Issuer, string Audience, SymmetricSecurityKey SigningKey)
{
    public const string RoleClaim = "role";

    public static JwtSettings From(IConfiguration configuration, IHostEnvironment environment)
    {
        var key = configuration["Jwt:SigningKey"];
        byte[] keyBytes;
        if (!string.IsNullOrEmpty(key))
        {
            keyBytes = Encoding.UTF8.GetBytes(key);
        }
        else if (environment.IsDevelopment())
        {
            // A new random key on every start: nothing to commit, nothing to leak.
            keyBytes = RandomNumberGenerator.GetBytes(32);
        }
        else
        {
            throw new InvalidOperationException("Jwt:SigningKey is required outside Development.");
        }

        if (keyBytes.Length < 32)
        {
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");
        }

        return new JwtSettings(
            configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is required."),
            configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is required."),
            new SymmetricSecurityKey(keyBytes));
    }
}

public static class JwtSetup
{
    public static IServiceCollection AddJwtSecurity(this IServiceCollection services, JwtSettings settings)
    {
        services.AddSingleton(settings);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = settings.Issuer,
                ValidAudience = settings.Audience,
                IssuerSigningKey = settings.SigningKey,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                NameClaimType = "sub",
                RoleClaimType = JwtSettings.RoleClaim,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
        });

        services.AddAuthorizationBuilder()
            .AddPolicy(Roles.Customer, p => p.RequireClaim("sub").RequireRole(Roles.Customer))
            .AddPolicy(Roles.Teller, p => p.RequireClaim("sub").RequireRole(Roles.Teller))
            .AddPolicy(Roles.Auditor, p => p.RequireClaim("sub").RequireRole(Roles.Auditor));
        return services;
    }
}