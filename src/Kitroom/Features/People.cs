using System.Net.Mail;
using Kitroom.Data;

namespace Kitroom.Features;

public static class People
{
    public const string ListSql = """
        SELECT u.id, u.name, u.job, u.team, u.role, u.active, u.start_date, u.leave_date, u.manager_id, coalesce(u.leave_date, u.start_date) - current_date AS days,
               t.done, t.total + CASE WHEN u.leave_date IS NULL THEN 0 ELSE k.kit END AS steps, k.kit
        FROM users u
        CROSS JOIN LATERAL (SELECT count(*) AS total, count(done_at) AS done FROM tasks WHERE user_id = u.id) t
        CROSS JOIN LATERAL (SELECT count(*) AS kit FROM assets WHERE owner_id = u.id) k
        """;

    /// <summary>Someone with open checklist steps, or a leaver who still has kit.</summary>
    public const string InProgress = "(t.done < t.total OR (u.leave_date IS NOT NULL AND k.kit > 0))";

    private sealed record Starter(string? Name, string? Email, string? Job, string? Team, int? ManagerId, string? Role, DateOnly? Start, int[]? Kit);
    private sealed record Leaver(DateOnly? LastDay);
    private sealed record Step(bool Done, int? AssetId);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/people", (string? scope, CurrentUser me, Database db) =>
        {
            if (scope != "team") me.RequireIt();
            return db.Read(s => s.All($"{ListSql} WHERE {(scope == "team" ? "u.manager_id = @me" : "true")} ORDER BY {InProgress} DESC, u.active DESC, u.name", new { me = me.Id }));
        });

        api.MapGet("/people/me", (CurrentUser me, Database db) => db.Read(s => Detail(s, me.Id, me)));
        api.MapGet("/people/{id:int}", (int id, CurrentUser me, Database db) => db.Read(s => Detail(s, id, me)));

        api.MapPost("/people", (Starter body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            string name = body.Name?.Trim() ?? "", job = body.Job?.Trim() ?? "", team = body.Team?.Trim() ?? "", email = body.Email?.Trim().ToLowerInvariant() ?? "";
            if (name.Length is 0 or > 80 || job.Length is 0 or > 80 || team.Length is 0 or > 60 || body.Start is null) throw new ApiError(400, "Fill in the name, job title, team and first day.");
            if (email.Length > 200 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email) throw new ApiError(400, "Enter a full work email address.");
            if (body.Role is not ("staff" or "manager" or "it")) throw new ApiError(400, "Choose a role.");
            var password = Security.TemporaryPassword();
            return db.Write(async s =>
            {
                if (body.ManagerId is not null) await s.Need("SELECT id FROM users WHERE id = @ManagerId AND active AND role <> 'staff'", new { body.ManagerId }, "Choose a manager from the list.");
                var id = await s.Value<int>("""
                    INSERT INTO users (email, name, job, team, role, manager_id, start_date, password_hash, must_change)
                    VALUES (@email, @name, @job, @team, @Role, @ManagerId::int, @Start, @hash, true) RETURNING id
                    """, new { email, name, job, team, body.Role, body.ManagerId, body.Start, hash = Security.Hash(password) });
                await AddStep(s, id, "Create account and email", "it");
                await AddStep(s, id, $"Add to {team} groups", "it");
                foreach (var item in await s.All("SELECT id, name FROM items WHERE kind = 'equipment' AND id = ANY(@kit) ORDER BY id", new { kit = body.Kit ?? [] }))
                    await AddStep(s, id, $"Assign {item.Get<string>("name").ToLowerInvariant()}", "it", "assign", item.Get<int>("id"));
                await AddStep(s, id, "Book first-day welcome", "manager");
                await AddStep(s, id, "Confirm desk or remote days", "manager");
                await s.Log(me.Id, $"Added starter {name}", user: id);
                return new { id, password };
            });
        });

        api.MapPost("/people/{id:int}/leaver", async (int id, Leaver body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            if (body.LastDay is null) throw new ApiError(400, "Choose the last day.");
            if (id == me.Id) throw new ApiError(400, "Ask another IT account to do this for you.");
            await db.Write(async s =>
            {
                var person = await s.One("UPDATE users SET leave_date = @LastDay WHERE id = @id AND active AND leave_date IS NULL RETURNING name", new { id, body.LastDay })
                    ?? throw new ApiError(409, "This person is already leaving or has left.");
                await s.Run("DELETE FROM tasks WHERE user_id = @id AND done_at IS NULL", new { id });
                await AddStep(s, id, "Close account on last day", "it", "disable");
                foreach (var grant in await s.All("SELECT i.id, i.name FROM access_grants g JOIN items i ON i.id = g.item_id WHERE g.user_id = @id ORDER BY i.name", new { id }))
                    await AddStep(s, id, $"Remove {grant["name"]}", "it", "remove", grant.Get<int>("id"));
                await AddStep(s, id, "Hand over files", "manager");
                await s.Log(me.Id, $"Started leaver process for {person["name"]}", user: id);
            });
            return Results.NoContent();
        });

        api.MapPost("/people/{id:int}/password", (int id, CurrentUser me, Database db, AppSettings settings) =>
        {
            me.RequireIt();
            if (settings.Demo) throw new ApiError(403, "Passwords are switched off in the demo.");
            var password = Security.TemporaryPassword();
            return db.Write(async s =>
            {
                if (await s.Run("UPDATE users SET password_hash = @hash, must_change = true, stamp = gen_random_uuid(), failed_logins = 0, locked_until = NULL WHERE id = @id AND active", new { id, hash = Security.Hash(password) }) == 0)
                    throw new ApiError(404, "That account is closed or does not exist.");
                await s.Log(me.Id, "Reset a password", user: id);
                return new { id, password };
            });
        });

        api.MapPost("/tasks/{id:int}", async (int id, Step body, CurrentUser me, Database db) =>
        {
            await db.Write(async s =>
            {
                var task = await s.Need("SELECT t.*, u.manager_id, u.name FROM tasks t JOIN users u ON u.id = t.user_id WHERE t.id = @id FOR UPDATE OF t", new { id }, "That step does not exist.");
                var allowed = task.Get<string>("side") == "it" ? me.IsIt : task["manager_id"] is int manager && manager == me.Id;
                if (!allowed) throw new ApiError(403, "That step belongs to someone else.");
                if (task.Has("done_at") == body.Done) return;
                int userId = task.Get<int>("user_id");
                switch (task.Get<string>("action"))
                {
                    case "assign" when body.Done:
                        if (body.AssetId is null) throw new ApiError(400, "Choose which one to hand over.");
                        await Assets.Give(s, me, body.AssetId.Value, userId, null, task.Get<int>("item_id"));
                        return;
                    case "assign":
                        throw new ApiError(409, "Return the asset to stock instead.");
                    case "disable":
                        if (userId == me.Id) throw new ApiError(400, "You cannot close your own account.");
                        await s.Run("UPDATE users SET active = NOT @Done, stamp = gen_random_uuid() WHERE id = @userId", new { userId, body.Done });
                        break;
                    case "remove":
                        await s.Run(body.Done ? "DELETE FROM access_grants WHERE user_id = @userId AND item_id = @item" : "INSERT INTO access_grants (user_id, item_id) VALUES (@userId, @item) ON CONFLICT DO NOTHING",
                            new { userId, item = task.Get<int>("item_id") });
                        break;
                }
                await s.Run("UPDATE tasks SET done_at = CASE WHEN @Done THEN now() END WHERE id = @id", new { id, body.Done });
                await s.Log(me.Id, $"{task["name"]}: {task["title"]}, {(body.Done ? "done" : "reopened")}", user: userId);
            });
            return Results.NoContent();
        });
    }

    private static Task AddStep(Session s, int userId, string title, string side, string action = "", int? itemId = null) =>
        s.Run("INSERT INTO tasks (user_id, title, side, action, item_id) VALUES (@userId, @title, @side, @action, @itemId::int)", new { userId, title, side, action, itemId });

    private static async Task<Row> Detail(Session s, int id, CurrentUser me)
    {
        var args = new { id, me = me.Id, me.IsIt };
        var person = await s.Need(ListSql + " WHERE u.id = @id AND (@IsIt OR u.id = @me OR u.manager_id = @me)", args, "That person is not on your list.");
        person["tasks"] = await s.All("SELECT id, title, side, action, item_id, done_at IS NOT NULL AS done FROM tasks WHERE user_id = @id ORDER BY id", args);
        person["assets"] = await s.All(Assets.ListSql + " WHERE a.owner_id = @id ORDER BY a.id", args);
        person["access"] = await s.All("SELECT i.name, g.at FROM access_grants g JOIN items i ON i.id = g.item_id WHERE g.user_id = @id ORDER BY i.name", args);
        return person;
    }
}
