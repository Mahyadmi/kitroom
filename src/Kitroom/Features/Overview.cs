using Kitroom.Data;

namespace Kitroom.Features;

public static class Overview
{
    public static void Map(RouteGroupBuilder api)
    {
        // Numbers for the badges in the menu.
        api.MapGet("/counts", (CurrentUser me, Database db) => db.Read(s => s.One("""
            SELECT (SELECT count(*) FROM requests WHERE status = 'it' AND @IsIt) AS it,
                   (SELECT count(*) FROM requests r JOIN users u ON u.id = r.user_id WHERE r.status = 'manager' AND u.manager_id = @Id) AS approvals
            """, new { me.Id, me.IsIt })));

        api.MapGet("/overview", (CurrentUser me, Database db) =>
        {
            me.RequireIt();
            return db.Read(async s => new
            {
                assets = await s.All("SELECT a.id, a.tag, a.item_id, a.status, u.name AS owner FROM assets a LEFT JOIN users u ON u.id = a.owner_id WHERE a.status <> 'retired' ORDER BY array_position(ARRAY['assigned','repair','stock'], a.status), a.id"),
                types = await s.All(Settings.TypesSql),
                requests = await s.All(Requests.ListSql + " WHERE r.status = 'it' ORDER BY r.created_at"),
                moves = await s.All(People.ListSql + " WHERE " + People.InProgress + " ORDER BY coalesce(u.leave_date, u.start_date)"),
                warranties = await s.All(Assets.ListSql + " WHERE a.status <> 'retired' AND a.warranty <= current_date + 60 ORDER BY a.warranty LIMIT 20"),
                overdue = await s.All(Assets.ListSql + " WHERE a.due_back < current_date ORDER BY a.due_back"),
            });
        });

        api.MapGet("/events", (int? before, CurrentUser me, Database db) =>
        {
            me.RequireIt();
            return db.Read(s => s.All("""
                SELECT e.id, e.at, e.text, u.name AS actor FROM events e LEFT JOIN users u ON u.id = e.actor_id
                WHERE (e.at, e.id) < (SELECT at, id FROM events WHERE id = @before::bigint) OR @before::bigint IS NULL
                ORDER BY e.at DESC, e.id DESC LIMIT 50
                """, new { before }));
        });

        api.MapGet("/reports", (CurrentUser me, Database db) =>
        {
            me.RequireIt();
            return db.Read(async s => new
            {
                summary = await s.One("""
                    SELECT count(*) AS assets, coalesce(sum(cost), 0) AS cost,
                           count(*) FILTER (WHERE status = 'assigned') AS assigned,
                           count(*) FILTER (WHERE warranty < current_date) AS out_of_warranty,
                           (SELECT round(avg(extract(epoch FROM closed_at - created_at) / 86400), 1) FROM requests WHERE status = 'done' AND closed_at > now() - interval '90 days') AS days_to_finish
                    FROM assets WHERE status <> 'retired'
                    """),
                teams = await s.All("SELECT u.team AS name, count(*) AS assets, sum(a.cost) AS cost FROM assets a JOIN users u ON u.id = a.owner_id GROUP BY u.team ORDER BY cost DESC"),
                years = await s.All("SELECT CASE WHEN bought > current_date - interval '1 year' THEN 'Under 1 year' WHEN bought > current_date - interval '2 years' THEN '1 to 2 years' WHEN bought > current_date - interval '3 years' THEN '2 to 3 years' ELSE 'Over 3 years' END AS name, count(*) AS assets, min(current_date - bought) AS age FROM assets WHERE status <> 'retired' GROUP BY 1 ORDER BY age"),
                wanted = await s.All("SELECT i.name, count(*) AS requests FROM requests r JOIN items i ON i.id = r.item_id WHERE r.created_at > now() - interval '90 days' GROUP BY i.name ORDER BY requests DESC, i.name LIMIT 8"),
            });
        });
    }
}
