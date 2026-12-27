using System.Reflection;

namespace Kitroom.Data;

/// <summary>Runs each embedded .sql file once, in name order.</summary>
public static class Migrator
{
    public static Task Run(Database db) => db.Write(async s =>
    {
        // Stops two copies of the app migrating at the same time.
        await s.Run("SELECT pg_advisory_xact_lock(727001)");
        await s.Run("CREATE TABLE IF NOT EXISTS schema_migrations (name text PRIMARY KEY, at timestamptz NOT NULL DEFAULT now())");
        var done = (await s.All("SELECT name FROM schema_migrations")).Select(r => r.Get<string>("name")).ToHashSet();
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order())
        {
            if (done.Contains(name)) continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            await s.Run(await reader.ReadToEndAsync());
            await s.Run("INSERT INTO schema_migrations (name) VALUES (@name)", new { name });
        }
    });
}
