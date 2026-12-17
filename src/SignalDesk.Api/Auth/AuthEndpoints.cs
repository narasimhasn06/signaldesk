using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Api.Auth;

public sealed record LoginRequest(string? Email, string? Password);
public sealed record UserDto(Guid Id, string Email, string Name, bool IsDemo);
public sealed record LoginResponse(string AccessToken, int ExpiresIn, UserDto User);

public static class AuthEndpoints
{
    // Same answer for an unknown email and a wrong password, so sign-in can't be used to find accounts.
    private const string Failed = "Invalid email or password.";

    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/api/auth/login", async (LoginRequest req, SignalDeskDbContext db, IPasswordHasher<AppUser> hasher,
            TokenService tokens, IActivityLogger activity, HttpContext http, TimeProvider clock) =>
        {
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            var user = email.Length == 0 ? null : await db.Users.SingleOrDefaultAsync(u => u.Email == email);
            var ok = user is not null && !string.IsNullOrEmpty(user.PasswordHash) &&
                     hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password ?? "") != PasswordVerificationResult.Failed;

            if (!ok)
            {
                await activity.LogAsync(null, user?.Id.ToString() ?? "anonymous", ActivityActions.LoginFailed,
                    new { email = email.Length > 0 ? email : "(empty)" }, http.TraceIdentifier);
                return Results.Problem(Failed, statusCode: StatusCodes.Status401Unauthorized);
            }

            user!.LastLoginAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            await activity.LogAsync(null, user.Id.ToString(), ActivityActions.LoginSucceeded, new { email }, http.TraceIdentifier);

            var token = tokens.Issue(user);
            return Results.Ok(new LoginResponse(token.AccessToken, token.ExpiresIn,
                new UserDto(user.Id, user.Email, user.DisplayName, user.IsDemo)));
        }).AllowAnonymous().RequireRateLimiting(RateLimits.LoginPolicy);
    }
}
