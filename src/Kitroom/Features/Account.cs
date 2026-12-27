using Kitroom.Data;
using Microsoft.AspNetCore.Authentication;

namespace Kitroom.Features;

public static class Account
{
    private sealed record Login(string? Email, string? Password);
    private sealed record DemoLogin(string? Role);
    private sealed record NewPassword(string? Current, string? Password);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/session", async (HttpContext http, Database db, AppSettings settings) =>
        {
            var me = http.Items["user"] as CurrentUser;
            var profile = me is null ? null : await db.Read(s => s.One("""
                SELECT u.id, u.name, u.email, u.job, u.team, u.role, u.must_change, m.name AS manager,
                       EXISTS (SELECT 1 FROM users r WHERE r.manager_id = u.id) AS leads
                FROM users u LEFT JOIN users m ON m.id = u.manager_id WHERE u.id = @Id
                """, new { me.Id }));
            return new { user = profile, demo = settings.Demo, helpdesk = settings.HelpdeskUrl };
        });

        api.MapPost("/login", async (Login body, HttpContext http, Database db) =>
        {
            var email = (body.Email ?? "").Trim().ToLowerInvariant();
            var password = body.Password ?? "";
            if (password.Length > 200) password = "";
            var user = await db.Read(s => s.One("SELECT id, stamp, password_hash, locked_until > now() AS locked FROM users WHERE email = @email AND active", new { email }));
            var correct = Security.Verify(user?["password_hash"] as string, password);
            if (user is null || user["locked"] is true || !correct)
            {
                // Five wrong passwords lock the account for 15 minutes.
                if (user is not null && user["locked"] is not true)
                    await db.Write(s => s.Run("""
                        UPDATE users SET failed_logins = CASE WHEN failed_logins >= 4 THEN 0 ELSE failed_logins + 1 END,
                               locked_until = CASE WHEN failed_logins >= 4 THEN now() + interval '15 minutes' END WHERE id = @id
                        """, new { id = user.Get<int>("id") }));
                throw new ApiError(401, "That email and password do not match. After five tries the account locks for 15 minutes.");
            }
            await db.Write(s => s.Run("UPDATE users SET failed_logins = 0, locked_until = NULL WHERE id = @id", new { id = user.Get<int>("id") }));
            await Security.SignIn(http, user.Get<int>("id"), user.Get<Guid>("stamp"));
            return Results.NoContent();
        }).RequireRateLimiting("sign-in");

        api.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        });

        api.MapPost("/password", async (NewPassword body, CurrentUser me, HttpContext http, Database db, AppSettings settings) =>
        {
            if (settings.Demo) throw new ApiError(403, "Passwords are switched off in the demo.");
            var user = await db.Read(s => s.Need("SELECT password_hash FROM users WHERE id = @Id", new { me.Id }, "Account not found."));
            if (!Security.Verify(user["password_hash"] as string, body.Current ?? "")) throw new ApiError(400, "Your current password is not right.");
            Security.CheckStrength(body.Password ?? "");
            if (body.Password == body.Current) throw new ApiError(400, "Choose a password you have not just used.");
            var stamp = Guid.NewGuid();
            await db.Write(s => s.Run("UPDATE users SET password_hash = @hash, must_change = false, stamp = @stamp WHERE id = @Id",
                new { hash = Security.Hash(body.Password!), stamp, me.Id }));
            await Security.SignIn(http, me.Id, stamp);
            return Results.NoContent();
        }).RequireRateLimiting("sign-in");

        api.MapPost("/demo/login", async (DemoLogin body, HttpContext http, Database db, AppSettings settings) =>
        {
            if (!settings.Demo) throw new ApiError(404, "Not found.");
            var email = body.Role switch { "it" => "dan", "manager" => "tom", _ => "aisha" } + "@larkfield.example";
            var user = await db.Read(s => s.Need("SELECT id, stamp FROM users WHERE email = @email AND active", new { email }, "Someone closed that demo account. Reset the demo to bring it back."));
            await Security.SignIn(http, user.Get<int>("id"), user.Get<Guid>("stamp"));
            return Results.NoContent();
        }).RequireRateLimiting("sign-in");

        api.MapPost("/demo/reset", async (Database db, AppSettings settings) =>
        {
            if (!settings.Demo) throw new ApiError(404, "Not found.");
            await db.Write(DemoData.Load);
            return Results.NoContent();
        }).RequireRateLimiting("sign-in");
    }
}
