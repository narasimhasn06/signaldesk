using System.Text;

namespace SignalDesk.Api.Auth;

public sealed class JwtSettings
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "signaldesk";
    public string Audience { get; set; } = "signaldesk-api";
    /// <summary>From .env (JWT_SIGNING_KEY) or user-secrets only.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenHours { get; set; } = 8;

    public bool HasStrongKey => Encoding.UTF8.GetByteCount(SigningKey) >= 32;
}
