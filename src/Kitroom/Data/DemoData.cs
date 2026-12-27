namespace Kitroom.Data;

/// <summary>Sample data for Larkfield, a made-up company. Dates are relative to today so the demo never looks stale.</summary>
public static class DemoData
{
    public static async Task Load(Session s)
    {
        // Refuse to wipe a database that holds real accounts, even if DEMO was switched on by mistake.
        if (await s.Value<bool>("SELECT EXISTS (SELECT 1 FROM users) AND NOT EXISTS (SELECT 1 FROM users WHERE email = 'tom@larkfield.example')"))
            throw new InvalidOperationException("This database holds real accounts, so the demo data was not loaded. Turn DEMO off.");
        await s.Run("TRUNCATE users, items, assets, requests, comments, access_grants, tasks, events RESTART IDENTITY CASCADE; ALTER SEQUENCE asset_tag RESTART WITH 1001");
        await s.Run("""
            INSERT INTO items (name, kind, min_stock) VALUES
            ('Laptop','equipment',3),('Monitor','equipment',2),('Dock','equipment',2),('Phone','equipment',2),('Headset','equipment',2),
            ('Finance shared drive','access',0),('Payroll system','access',0),('Marketing mailbox','access',0),('Remote access','access',0),('Power BI licence','access',0),('Visio licence','access',0);

            INSERT INTO users (email, name, job, team, role, manager_id, start_date, leave_date)
            SELECT lower(split_part(name, ' ', 1)) || '@larkfield.example', name, job, team, role, manager, current_date + days, current_date + leaves
            FROM (VALUES
              ('Tom Whitfield','Finance manager','Finance','manager',NULL::int,-1900,NULL::int),
              ('Nadia Rossi','Operations manager','Operations','manager',NULL,-1500,NULL),
              ('Dan Okafor','IT support technician','IT','it',NULL,-700,NULL),
              ('Aisha Khan','Finance assistant','Finance','staff',1,-420,NULL),
              ('Grace Lin','Payroll officer','Finance','staff',1,-260,NULL),
              ('Callum Reid','Warehouse lead','Operations','staff',2,-980,NULL),
              ('Owen Pugh','Marketing executive','Marketing','staff',2,-610,4),
              ('Beth Hartley','Accounts assistant','Finance','staff',1,5,NULL),
              ('Sam Adeyemi','Stock controller','Operations','staff',2,12,NULL)
            ) AS v (name, job, team, role, manager, days, leaves);

            INSERT INTO assets (item_id, model, serial, status, owner_id, due_back, cost, bought, warranty)
            SELECT i.id, model, upper(substr(md5(n::text || model), 1, 9)), v.status, owner, current_date + due, price,
                   (current_date - make_interval(months => age))::date, (current_date - make_interval(months => age) + interval '36 months 9 days')::date
            FROM (VALUES
              (1,'Laptop','Dell Latitude 5450','assigned',4,NULL::int,890,14),(2,'Laptop','Dell Latitude 5450','assigned',1,NULL,890,14),
              (3,'Laptop','Lenovo ThinkPad T14','assigned',3,NULL,1040,9),(4,'Laptop','Lenovo ThinkPad T14','assigned',5,NULL,1040,9),
              (5,'Laptop','Dell Latitude 5420','assigned',6,NULL,760,35),(6,'Laptop','Lenovo ThinkPad T14','assigned',2,NULL,1040,9),
              (7,'Laptop','Dell Latitude 5420','assigned',7,NULL,760,35),(8,'Laptop','Lenovo ThinkPad T14','stock',NULL,NULL,1040,2),
              (9,'Laptop','Lenovo ThinkPad T14','stock',NULL,NULL,1040,2),(10,'Laptop','Dell Latitude 5420','repair',NULL,NULL,760,35),
              (11,'Monitor','Dell P2423D','assigned',4,NULL,210,14),(12,'Monitor','Dell P2423D','assigned',1,NULL,210,14),
              (13,'Monitor','Dell P2423D','assigned',5,NULL,210,14),(14,'Monitor','Dell P2423D','assigned',3,NULL,210,14),
              (15,'Monitor','Dell P2423D','stock',NULL,NULL,210,5),(16,'Monitor','Dell P2423D','stock',NULL,NULL,210,5),(17,'Monitor','Dell P2423D','stock',NULL,NULL,210,5),
              (18,'Dock','Dell WD19S','assigned',1,NULL,150,14),(19,'Dock','Dell WD19S','assigned',2,NULL,150,14),(20,'Dock','Dell WD19S','stock',NULL,NULL,150,14),(21,'Dock','Dell WD19S','stock',NULL,NULL,150,14),
              (22,'Phone','Samsung Galaxy A55','assigned',6,NULL,330,8),(23,'Phone','Samsung Galaxy A55','assigned',2,NULL,330,8),(24,'Phone','Samsung Galaxy A55','assigned',7,NULL,330,8),(25,'Phone','Samsung Galaxy A55','stock',NULL,NULL,330,8),
              (26,'Headset','Jabra Evolve2 40','assigned',4,NULL,85,12),(27,'Headset','Jabra Evolve2 40','assigned',5,-2,85,12),(28,'Headset','Jabra Evolve2 40','stock',NULL,NULL,85,12),(29,'Headset','Jabra Evolve2 40','stock',NULL,NULL,85,12),(30,'Headset','Jabra Evolve2 40','repair',NULL,NULL,85,12)
            ) AS v (n, type, model, status, owner, due, price, age) JOIN items i ON i.name = v.type ORDER BY n;

            INSERT INTO access_grants (user_id, item_id) VALUES (4,6),(5,6),(5,7),(7,8);

            INSERT INTO requests (user_id, created_by, item_id, reason, status, note, created_at, decided_at, closed_at) VALUES
              (5,5,11,'Drawing process maps.','declined','Use the shared licence on the Finance PC for now.',now()-interval '31 days',now()-interval '30 days',now()-interval '30 days'),
              (4,4,6,'Needed for monthly reports.','done','',now()-interval '24 days',now()-interval '23 days',now()-interval '22 days'),
              (4,4,2,'Second screen for reconciliations.','it','',now()-interval '4 days',now()-interval '3 days',NULL),
              (6,6,5,'Joining daily calls from the warehouse office.','it','',now()-interval '3 days',now()-interval '2 days',NULL),
              (4,4,7,'Covering for Grace in January.','manager','',now()-interval '1 day',NULL,NULL),
              (5,5,3,'Moving to two screens for month end.','manager','',now()-interval '20 hours',NULL,NULL);
            INSERT INTO comments (request_id, user_id, body, at) VALUES
              (1003,3,'We have a 24 inch in stock. Does your desk have a free power socket?',now()-interval '2 days'),(1003,4,'Yes, two spare.',now()-interval '1 day');

            INSERT INTO tasks (user_id, title, side, action, item_id, done_at) VALUES
              (8,'Create account and email','it','',NULL,now()),(8,'Add to Finance groups','it','',NULL,now()),(8,'Assign laptop','it','assign',1,NULL),(8,'Assign headset','it','assign',5,NULL),(8,'Book first-day welcome','manager','',NULL,now()),(8,'Confirm desk or remote days','manager','',NULL,NULL),
              (9,'Create account and email','it','',NULL,NULL),(9,'Add to Operations groups','it','',NULL,NULL),(9,'Assign laptop','it','assign',1,NULL),(9,'Assign phone','it','assign',4,NULL),(9,'Book first-day welcome','manager','',NULL,NULL),(9,'Confirm desk or remote days','manager','',NULL,NULL),
              (7,'Close account on last day','it','disable',NULL,NULL),(7,'Remove Marketing mailbox','it','remove',8,NULL),(7,'Hand over files','manager','',NULL,now());

            INSERT INTO events (at, actor_id, asset_id, text) SELECT bought, 3, id, 'Added ' || tag || ' to the register' FROM assets;
            INSERT INTO events (at, actor_id, asset_id, user_id, text) SELECT bought + 1, 3, a.id, u.id, 'Assigned ' || tag || ' to ' || u.name FROM assets a JOIN users u ON u.id = owner_id;
            INSERT INTO events (at, actor_id, asset_id, text) SELECT now() - interval '6 days', 3, id, 'Sent ' || tag || ' for repair' FROM assets WHERE status = 'repair';
            INSERT INTO events (at, actor_id, request_id, text) SELECT created_at, created_by, id, 'Sent request ' || id FROM requests;
            INSERT INTO events (at, actor_id, request_id, text) SELECT decided_at, u.manager_id, r.id, CASE status WHEN 'declined' THEN 'Declined' ELSE 'Approved' END || ' request ' || r.id FROM requests r JOIN users u ON u.id = r.user_id WHERE decided_at IS NOT NULL;
            INSERT INTO events (at, actor_id, request_id, text) SELECT closed_at, 3, id, 'Gave access for request ' || id FROM requests WHERE status = 'done';
            """);
    }
}
