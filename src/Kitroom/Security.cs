using System.Security.Claims;
using System.Security.Cryptography;
using Kitroom.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Kitroom;

/// <summary>An error that is safe to show to the person using the app.</summary>
public sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status => status;
}

/// <summary>The signed-in person, read fresh from the database on every request.</summary>
public sealed record CurrentUser(int Id, string Name, string Role, bool MustChange)
{
    public bool IsIt => Role == "it";

    public void RequireIt()
    {
        if (!IsIt) throw new ApiError(403, "Only IT can do that.");
    }

    public static ValueTask<CurrentUser> BindAsync(HttpContext context) =>
        ValueTask.FromResult(context.Items["user"] as CurrentUser ?? throw new ApiError(401, "Sign in to continue."));
}

public static class Security
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly string Decoy = Hash("not a real password");

    public static string Hash(string password) => Hasher.HashPassword(new object(), password);

    /// <summary>Checks against a decoy when there is no account, so timing does not reveal which emails exist.</summary>
    public static bool Verify(string? hash, string password) =>
        Hasher.VerifyHashedPassword(new object(), hash ?? Decoy, password) != PasswordVerificationResult.Failed && hash is not null;

    public static void CheckStrength(string password)
    {
        if (password.Length is < 12 or > 200) throw new ApiError(400, "Use a password of at least 12 characters.");
    }

    public static string TemporaryPassword() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyzACDEFGHJKLMNPQRTUVWXY34679", 16);

    public static Task SignIn(HttpContext context, int id, Guid stamp) => context.SignInAsync(
        new ClaimsPrincipal(new ClaimsIdentity([new("id", id.ToString()), new("stamp", stamp.ToString())], CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = true });

    /// <summary>Rejects the cookie if the account was closed or its password changed since sign-in.</summary>
    public static async Task Validate(CookieValidatePrincipalContext context)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<Database>();
        if (int.TryParse(context.Principal?.FindFirstValue("id"), out var id) && Guid.TryParse(context.Principal.FindFirstValue("stamp"), out var stamp))
        {
            var row = await db.Read(s => s.One("SELECT name, role, must_change FROM users WHERE id = @id AND stamp = @stamp AND active", new { id, stamp }));
            if (row is not null)
            {
                context.HttpContext.Items["user"] = new CurrentUser(id, row.Get<string>("name"), row.Get<string>("role"), row.Get<bool>("must_change"));
                return;
            }
        }
        context.RejectPrincipal();
    }
}
