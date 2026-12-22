using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>
/// Encrypts channel tokens before they reach the database, and the OAuth "state" value that ties a LinkedIn callback
/// to the workspace and owner who started it (valid 15 minutes). Both use ASP.NET Data Protection.
/// </summary>
public sealed class TokenProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _tokens = provider.CreateProtector("SignalDesk.ChannelTokens.v1");
    private readonly ITimeLimitedDataProtector _state = provider.CreateProtector("SignalDesk.OAuthState.v1").ToTimeLimitedDataProtector();

    public string Protect(string token) => _tokens.Protect(token);

    public string Unprotect(string protectedToken) => _tokens.Unprotect(protectedToken);

    public string ProtectState(string payload, TimeSpan lifetime) => _state.Protect(payload, lifetime);

    /// <summary>The payload, or null when the state is forged, altered or older than its lifetime.</summary>
    public string? UnprotectState(string state)
    {
        try { return _state.Unprotect(state); }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}

/// <summary>Keeps the Data Protection key ring in Postgres (table data_protection_keys), so tokens survive a rebuilt container.</summary>
public sealed class DbXmlRepository(IServiceScopeFactory scopes) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        return db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml).ToList()
            .Where(x => !string.IsNullOrEmpty(x)).Select(x => XElement.Parse(x!)).ToList();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        db.DataProtectionKeys.Add(new DataProtectionKeyRow { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) });
        db.SaveChanges();
    }
}
