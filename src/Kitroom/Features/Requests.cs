using Kitroom.Data;

namespace Kitroom.Features;

public static class Requests
{
    public const string ListSql = """
        SELECT r.id, r.status, r.reason, r.note, r.created_at, r.item_id, i.name AS item, i.kind, r.user_id, u.name AS person, m.name AS manager,
               (SELECT count(*) FROM comments c WHERE c.request_id = r.id) AS comments
        FROM requests r JOIN items i ON i.id = r.item_id JOIN users u ON u.id = r.user_id LEFT JOIN users m ON m.id = u.manager_id
        """;

    private const string Visible = "(@IsIt OR r.user_id = @me OR u.manager_id = @me)";

    private sealed record NewRequest(int ItemId, int? UserId, string? Reason);
    private sealed record Decision(string? Note);
    private sealed record Fulfil(int? AssetId, DateOnly? DueBack);
    private sealed record Comment(string? Body);

    public static void Map(RouteGroupBuilder api)
    {
        // scope: mine, team or all
        api.MapGet("/requests", (string? scope, CurrentUser me, Database db) =>
        {
            if (scope == "all") me.RequireIt();
            var where = scope switch { "all" => "true", "team" => "u.manager_id = @me", _ => "r.user_id = @me" };
            return db.Read(s => s.All($"{ListSql} WHERE {where} ORDER BY r.status IN ('done','declined','cancelled'), r.created_at DESC LIMIT 200", new { me = me.Id }));
        });

        api.MapGet("/requests/{id:int}", (int id, CurrentUser me, Database db) => db.Read(async s =>
        {
            var request = await s.Need($"{ListSql} WHERE r.id = @id AND {Visible}", new { id, me.IsIt, me = me.Id }, "That request does not exist.");
            request["thread"] = await s.All("""
                SELECT c.at, u.name AS who, c.body AS text, true AS comment FROM comments c JOIN users u ON u.id = c.user_id WHERE c.request_id = @id
                UNION ALL SELECT e.at, u.name, e.text, false FROM events e LEFT JOIN users u ON u.id = e.actor_id WHERE e.request_id = @id ORDER BY at
                """, new { id });
            return request;
        }));

        api.MapPost("/requests", (NewRequest body, CurrentUser me, Database db) =>
        {
            var reason = body.Reason?.Trim() ?? "";
            if (reason.Length is 0 or > 500) throw new ApiError(400, "Add a short reason so your manager can decide.");
            var userId = body.UserId ?? me.Id;
            if (userId != me.Id) me.RequireIt();
            return db.Write(async s =>
            {
                var item = await s.Need("SELECT name FROM items WHERE id = @ItemId", new { body.ItemId }, "Choose something from the list.");
                var person = await s.Need("SELECT manager_id FROM users WHERE id = @userId AND active", new { userId }, "That person has left or does not exist.");
                if (await s.One("SELECT 1 AS x FROM requests WHERE user_id = @userId AND item_id = @ItemId AND status IN ('manager','it')", new { userId, body.ItemId }) is not null)
                    throw new ApiError(409, "There is already an open request for that.");
                if (await s.One("SELECT 1 AS x FROM access_grants WHERE user_id = @userId AND item_id = @ItemId", new { userId, body.ItemId }) is not null)
                    throw new ApiError(409, "That access is already active.");
                // People without a manager go straight to IT.
                var row = (await s.One("INSERT INTO requests (user_id, created_by, item_id, reason, status) VALUES (@userId, @me, @ItemId, @reason, @status) RETURNING id",
                    new { userId, me = me.Id, body.ItemId, reason, status = person.Has("manager_id") ? "manager" : "it" }))!;
                await s.Log(me.Id, $"Sent request {row["id"]}", request: row.Get<int>("id"));
                return row;
            });
        });

        api.MapPost("/requests/{id:int}/{answer:regex(^(approve|decline)$)}", async (int id, string answer, Decision body, CurrentUser me, Database db) =>
        {
            var approve = answer == "approve";
            var note = body.Note?.Trim() ?? "";
            if (!approve && note.Length is 0 or > 500) throw new ApiError(400, "Give a short reason. The person will see it.");
            await db.Write(async s =>
            {
                // Only the person's own manager can decide, so not even IT can approve its own requests.
                _ = await s.One("""
                    UPDATE requests r SET status = @status, note = @note, decided_at = now(), closed_at = CASE WHEN @approve THEN NULL ELSE now() END
                    FROM users u WHERE u.id = r.user_id AND u.manager_id = @me AND r.id = @id AND r.status = 'manager' RETURNING r.id
                    """, new { id, me = me.Id, note, approve, status = approve ? "it" : "declined" })
                    ?? throw new ApiError(409, "This request is not waiting for you. It may have been answered already.");
                await s.Log(me.Id, $"{(approve ? "Approved" : "Declined")} request {id}", request: id);
            });
            return Results.NoContent();
        });

        api.MapPost("/requests/{id:int}/fulfil", async (int id, Fulfil body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            await db.Write(async s =>
            {
                var request = await s.One("SELECT r.user_id, r.item_id, i.kind, i.name FROM requests r JOIN items i ON i.id = r.item_id WHERE r.id = @id AND r.status = 'it' FOR UPDATE OF r", new { id })
                    ?? throw new ApiError(409, "This request is not ready for IT, or it is already done.");
                int userId = request.Get<int>("user_id"), itemId = request.Get<int>("item_id");
                if (request.Get<string>("kind") == "access")
                {
                    await s.Run("INSERT INTO access_grants (user_id, item_id) VALUES (@userId, @itemId) ON CONFLICT DO NOTHING", new { userId, itemId });
                    await s.Log(me.Id, $"Gave access for request {id}: {request["name"]}", user: userId, request: id);
                }
                else
                {
                    if (body.AssetId is null) throw new ApiError(400, "Choose which one to hand over.");
                    var tag = await Assets.Give(s, me, body.AssetId.Value, userId, body.DueBack, itemId);
                    await s.Log(me.Id, $"Handed over {tag} for request {id}", request: id);
                }
                await s.Run("UPDATE requests SET status = 'done', closed_at = now(), asset_id = @AssetId::int WHERE id = @id", new { id, body.AssetId });
            });
            return Results.NoContent();
        });

        api.MapPost("/requests/{id:int}/cancel", async (int id, CurrentUser me, Database db) =>
        {
            await db.Write(async s =>
            {
                if (await s.Run("UPDATE requests SET status = 'cancelled', closed_at = now() WHERE id = @id AND user_id = @me AND status IN ('manager','it')", new { id, me = me.Id }) == 0)
                    throw new ApiError(409, "Only you can cancel your request, and only before IT finishes it.");
                await s.Log(me.Id, $"Cancelled request {id}", request: id);
            });
            return Results.NoContent();
        });

        api.MapPost("/requests/{id:int}/comments", async (int id, Comment body, CurrentUser me, Database db) =>
        {
            var text = body.Body?.Trim() ?? "";
            if (text.Length is 0 or > 1000) throw new ApiError(400, "Write a message of up to 1,000 characters.");
            await db.Write(async s =>
            {
                await s.Need($"SELECT r.id FROM requests r JOIN users u ON u.id = r.user_id WHERE r.id = @id AND {Visible}", new { id, me.IsIt, me = me.Id }, "That request does not exist.");
                await s.Run("INSERT INTO comments (request_id, user_id, body) VALUES (@id, @me, @text)", new { id, me = me.Id, text });
            });
            return Results.NoContent();
        });
    }
}
