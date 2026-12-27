using Kitroom.Data;

namespace Kitroom;

public static class Startup
{
    /// <summary>Creates the first IT account from ADMIN_EMAIL and ADMIN_PASSWORD when the database is empty.</summary>
    public static Task FirstAccount(Database db, IConfiguration config) => db.Write(async s =>
    {
        // The demo starts fresh each time the app wakes, so its dates stay current.
        if (config.GetValue("DEMO", false)) { await DemoData.Load(s); return; }
        if (await s.Value<bool>("SELECT EXISTS (SELECT 1 FROM users)")) return;
        await s.Run("""
            INSERT INTO items (name, kind, min_stock) VALUES
            ('Laptop', 'equipment', 3), ('Monitor', 'equipment', 2), ('Dock', 'equipment', 2), ('Phone', 'equipment', 2), ('Headset', 'equipment', 2)
            ON CONFLICT DO NOTHING
            """);
        var email = config["ADMIN_EMAIL"]?.Trim().ToLowerInvariant();
        var password = config["ADMIN_PASSWORD"];
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("Set ADMIN_EMAIL and ADMIN_PASSWORD for the first start, or DEMO=true for sample data.");
        Security.CheckStrength(password);
        await s.Run("""
            INSERT INTO users (email, name, job, team, role, start_date, password_hash, must_change)
            VALUES (@email, 'IT admin', 'IT support', 'IT', 'it', current_date, @hash, true)
            """, new { email, hash = Security.Hash(password) });
    });
}

/// <summary>Puts the public demo back to its sample data every six hours.</summary>
public sealed class DemoResetter(Database db, ILogger<DemoResetter> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await timer.WaitForNextTickAsync(stop))
        {
            try { await db.Write(DemoData.Load); }
            catch (Exception e) { log.LogError(e, "Demo reset failed"); }
        }
    }
}
