using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SignalDesk.Core.Domain;

namespace SignalDesk.Api.Auth;

public sealed record IssuedToken(string AccessToken, int ExpiresIn);

/// <summary>Signs the access token. Roles are per workspace, so they are looked up per request, not put in the token.</summary>
public sealed class TokenService(IOptions<JwtSettings> options, TimeProvider clock)
{
    public IssuedToken Issue(AppUser user)
    {
        var jwt = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("email", user.Email),
            new("name", user.DisplayName),
            new("jti", Guid.NewGuid().ToString()),
        };
        if (user.IsDemo) claims.Add(new Claim("demo", "true"));

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(jwt.AccessTokenHours),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)), SecurityAlgorithms.HmacSha256),
        });
        return new IssuedToken(token, jwt.AccessTokenHours * 3600);
    }
}
