using Kitroom.Data;

namespace Kitroom.Features;

public static class Settings
{
    public const string TypesSql = """
        SELECT i.id, i.name, i.min_stock, count(a.id) FILTER (WHERE a.status = 'stock') AS free
        FROM items i LEFT JOIN assets a ON a.item_id = i.id WHERE i.kind = 'equipment' GROUP BY i.id ORDER BY i.id
        """;

    private sealed record Item(string? Name, string? Kind, int MinStock);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/items", (CurrentUser _, Database db) => db.Read(s => s.All("SELECT id, name, kind, min_stock FROM items ORDER BY kind DESC, id")));

        api.MapGet("/stock/{itemId:int}", (int itemId, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            return db.Read(s => s.All("SELECT id, tag, model FROM assets WHERE item_id = @itemId AND status = 'stock' ORDER BY bought, id LIMIT 200", new { itemId }));
        });

        api.MapPost("/items", (Item body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var name = Check(body);
            if (body.Kind is not ("equipment" or "access")) throw new ApiError(400, "Choose equipment or access.");
            return db.Write(async s =>
            {
                await s.Log(me.Id, $"Added {name} to the catalogue");
                return (await s.One("INSERT INTO items (name, kind, min_stock) VALUES (@name, @Kind, @MinStock) RETURNING id", new { name, body.Kind, body.MinStock }))!;
            });
        });

        api.MapPut("/items/{id:int}", async (int id, Item body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var name = Check(body);
            await db.Write(async s =>
            {
                if (await s.Run("UPDATE items SET name = @name, min_stock = @MinStock WHERE id = @id", new { id, name, body.MinStock }) == 0) throw new ApiError(404, "That item does not exist.");
                await s.Log(me.Id, $"Changed {name} in the catalogue");
            });
            return Results.NoContent();
        });
    }

    private static string Check(Item body)
    {
        var name = body.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60) throw new ApiError(400, "Give it a name of up to 60 characters.");
        if (body.MinStock is < 0 or > 1000) throw new ApiError(400, "Enter a minimum between 0 and 1,000.");
        return name;
    }
}
