using System.ComponentModel.DataAnnotations;

using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

using MoneyTransfer.Api.Security;

namespace MoneyTransfer.Api.Endpoints;

public sealed record DevTokenRequest(
    [property: Required, StringLength(64, MinimumLength = 1)] string UserId,
    [property: Required, AllowedValues(Roles.Customer, Roles.Teller, Roles.Auditor)] string Role);

public sealed record DevTokenResponse(string AccessToken);

/// <summary>
/// Stands in for the bank's identity provider so that the API can be tried locally. Only mapped in Development.
/// </summary>
public static class DevTokenEndpoint
{
    public static void MapDevTokenEndpoint(this IEndpointRouteBuilder app) =>
        app.MapPost("/dev/token", (DevTokenRequest request, JwtSettings settings, TimeProvider clock) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = settings.Issuer,
                    Audience = settings.Audience,
                    IssuedAt = now,
                    NotBefore = now,
                    Expires = now.AddHours(1),
                    Claims = new Dictionary<string, object>
                    {
                        [JwtRegisteredClaimNames.Sub] = request.UserId,
                        [JwtSettings.RoleClaim] = request.Role,
                    },
                    SigningCredentials = new SigningCredentials(settings.SigningKey, SecurityAlgorithms.HmacSha256),
                });
                return TypedResults.Ok(new DevTokenResponse(token));
            })
            .WithTags("Development only")
            .WithSummary("Get a test token")
            .AllowAnonymous();
}