using System.Globalization;
using System.Text;
using Kitroom.Data;

namespace Kitroom.Features;

public static class Assets
{
    public const string ListSql = """
        SELECT a.id, a.tag, a.item_id, i.name AS type, a.model, a.serial, a.status, a.owner_id, u.name AS owner,
               a.due_back, a.cost, a.bought, a.warranty,
               a.warranty - current_date AS warranty_days, a.due_back < current_date AS overdue
        FROM assets a JOIN items i ON i.id = a.item_id LEFT JOIN users u ON u.id = a.owner_id
        """;

    private const string Filter = """
         WHERE (@type::int IS NULL OR a.item_id = @type) AND (CASE WHEN @status = '' THEN a.status <> 'retired' ELSE a.status = @status END)
         AND (@q = '' OR strpos(lower(concat_ws(' ', a.tag, a.model, a.serial, i.name, u.name)), @q) > 0)
        """;

    private const int PageSize = 50;

    private sealed record NewAsset(int ItemId, string? Model, string? Serial, DateOnly? Warranty, decimal Cost);
    private sealed record Assign(int UserId, DateOnly? DueBack);
    private sealed record Import(string? Csv);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/assets", (string? q, int? type, string? status, int? page, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var args = new { q = (q ?? "").Trim().ToLowerInvariant(), type, status = status ?? "", skip = Math.Clamp(page ?? 0, 0, 10_000) * PageSize, take = PageSize };
            return db.Read(async s => new
            {
                total = await s.Value<long>("SELECT count(*) FROM assets a JOIN items i ON i.id = a.item_id LEFT JOIN users u ON u.id = a.owner_id" + Filter, args),
                size = PageSize,
                rows = await s.All(ListSql + Filter + " ORDER BY a.id LIMIT @take OFFSET @skip", args),
            });
        });

        api.MapGet("/assets.csv", async (string? q, int? type, string? status, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var rows = await db.Read(s => s.All(ListSql + Filter + " ORDER BY a.id", new { q = (q ?? "").Trim().ToLowerInvariant(), type, status = status ?? "" }));
            var text = new StringBuilder("Tag,Type,Model,Serial,Status,Assigned to,Cost,Bought,Warranty\r\n");
            foreach (var r in rows)
                text.AppendJoin(',', new[] { "tag", "type", "model", "serial", "status", "owner", "cost", "bought", "warranty" }.Select(c => Csv.Cell(r[c]))).Append("\r\n");
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text.ToString())).ToArray(), "text/csv", "kitroom-assets.csv");
        });

        api.MapGet("/assets/{id:int}", (int id, CurrentUser me, Database db) => db.Read(async s =>
        {
            // Staff see their own kit, managers also see their team's, IT sees everything.
            var asset = await s.Need(ListSql + " WHERE a.id = @id AND (@IsIt OR a.owner_id = @me OR u.manager_id = @me)", new { id, me.IsIt, me = me.Id }, "That asset is not in the register.");
            asset["history"] = me.IsIt ? await s.All("SELECT e.at, e.text, u.name AS actor FROM events e LEFT JOIN users u ON u.id = e.actor_id WHERE e.asset_id = @id ORDER BY e.at DESC, e.id DESC LIMIT 100", new { id }) : new List<Row>();
            return asset;
        }));

        api.MapPost("/assets", async (NewAsset body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            return await db.Write(s => Add(s, me, body.ItemId, body.Model, body.Serial, body.Warranty, body.Cost));
        });

        api.MapPost("/assets/import", async (Import body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var rows = Csv.Parse(body.Csv ?? "").Where(r => r.Any(c => c.Trim() != "")).ToList();
            if (rows.Count > 0 && rows[0][0].Trim().Equals("type", StringComparison.OrdinalIgnoreCase)) rows.RemoveAt(0);
            if (rows.Count is 0 or > 1000) throw new ApiError(400, "Paste between 1 and 1,000 rows.");
            // One transaction: either every row goes in or none does.
            return await db.Write(async s =>
            {
                var types = (await s.All("SELECT id, name FROM items WHERE kind = 'equipment'")).ToDictionary(r => r.Get<string>("name"), r => r.Get<int>("id"), StringComparer.OrdinalIgnoreCase);
                var serials = (await s.All("SELECT lower(serial) AS serial FROM assets")).Select(r => r.Get<string>("serial")).ToHashSet();
                for (var i = 0; i < rows.Count; i++)
                {
                    var cells = rows[i].Select(c => c.Trim()).ToArray();
                    string? problem = null;
                    decimal cost = 0;
                    DateOnly warranty = default;
                    if (cells.Length < 4) problem = "needs type, model, serial and warranty";
                    else if (!types.ContainsKey(cells[0])) problem = $"has an unknown type, \"{cells[0]}\"";
                    else if (!DateOnly.TryParseExact(cells[3], ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out warranty)) problem = "needs a warranty date like 2029-03-31 or 31/03/2029";
                    else if (cells.Length > 4 && cells[4] != "" && !decimal.TryParse(cells[4].Replace("£", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out cost)) problem = "has a cost that is not a number";
                    else if (!serials.Add(cells[2].ToLowerInvariant())) problem = $"repeats serial number {cells[2]}";
                    if (problem is not null) throw new ApiError(400, $"Row {i + 1} {problem}. Nothing was imported.");
                    await Add(s, me, types[cells[0]], cells[1], cells[2], warranty, cost);
                }
                return new { added = rows.Count };
            });
        });

        api.MapPost("/assets/{id:int}/assign", async (int id, Assign body, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            await db.Write(s => Give(s, me, id, body.UserId, body.DueBack));
            return Results.NoContent();
        });

        api.MapPost("/assets/{id:int}/{action:regex(^(return|repair|retire)$)}", async (int id, string action, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            var (status, from, text) = action switch
            {
                "return" => ("stock", new[] { "assigned", "repair" }, "Returned {0} to stock"),
                "repair" => ("repair", ["assigned", "stock"], "Sent {0} for repair"),
                _ => ("retired", ["stock", "repair"], "Retired {0}"),
            };
            await db.Write(async s =>
            {
                var row = await s.One("UPDATE assets SET status = @status, owner_id = NULL, due_back = NULL WHERE id = @id AND status = ANY(@from) RETURNING tag", new { id, status, from })
                    ?? throw new ApiError(409, "Someone has already changed this asset. Reload to see where it is now.");
                await s.Log(me.Id, string.Format(text, row["tag"]), asset: id);
            });
            return Results.NoContent();
        });
    }

    /// <summary>Hands an asset over. The WHERE clause means two people cannot give out the same one.</summary>
    public static async Task<string> Give(Session s, CurrentUser me, int assetId, int userId, DateOnly? due = null, int? itemId = null)
    {
        var person = await s.Need("SELECT name FROM users WHERE id = @userId AND active", new { userId }, "That person has left or does not exist.");
        var asset = await s.One("""
            UPDATE assets SET status = 'assigned', owner_id = @userId, due_back = @due::date
            WHERE id = @assetId AND status = 'stock' AND (@itemId::int IS NULL OR item_id = @itemId) RETURNING tag, item_id
            """, new { assetId, userId, due, itemId }) ?? throw new ApiError(409, "That asset is no longer in stock. Choose another.");
        // Tick the matching checklist step, if this person has one open.
        await s.Run("UPDATE tasks SET done_at = now() WHERE id = (SELECT id FROM tasks WHERE user_id = @userId AND action = 'assign' AND item_id = @item AND done_at IS NULL ORDER BY id LIMIT 1)",
            new { userId, item = asset.Get<int>("item_id") });
        await s.Log(me.Id, $"Assigned {asset["tag"]} to {person["name"]}", asset: assetId, user: userId);
        return asset.Get<string>("tag");
    }

    private static async Task<Row> Add(Session s, CurrentUser me, int itemId, string? model, string? serial, DateOnly? warranty, decimal cost)
    {
        model = model?.Trim() ?? "";
        serial = serial?.Trim() ?? "";
        if (model.Length is 0 or > 80 || serial.Length is 0 or > 60 || warranty is null) throw new ApiError(400, "Fill in the model, serial number and warranty date.");
        if (cost is < 0 or > 1_000_000) throw new ApiError(400, "Enter a cost between 0 and 1,000,000.");
        await s.Need("SELECT id FROM items WHERE id = @itemId AND kind = 'equipment'", new { itemId }, "Choose an equipment type.");
        var row = (await s.One("INSERT INTO assets (item_id, model, serial, warranty, cost) VALUES (@itemId, @model, @serial, @warranty, @cost) RETURNING id, tag", new { itemId, model, serial, warranty, cost }))!;
        await s.Log(me.Id, $"Added {row["tag"]} to the register", asset: row.Get<int>("id"));
        return row;
    }
}

public static class Csv
{
    /// <summary>Quotes a value and stops spreadsheets running it as a formula.</summary>
    public static string Cell(object? value)
    {
        var text = value switch { DateOnly d => d.ToString("yyyy-MM-dd"), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value?.ToString() ?? "" };
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return $"\"{text.Replace("\"", "\"\"")}\"";
    }

    /// <summary>Reads comma or tab separated text, including quoted cells, so a paste from Excel works too.</summary>
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c is ',' or '\t') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = []; }
            else if (c is not '\r' and not '\uFEFF') cell.Append(c);
        }
        row.Add(cell.ToString());
        rows.Add(row);
        return rows;
    }
}
