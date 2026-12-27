// End-to-end checks against a running copy of Kitroom and a real PostgreSQL database.
//   KITROOM_DEMO_URL  a copy started with DEMO=true (required)
//   KITROOM_REAL_URL  a copy started with ADMIN_EMAIL=admin@example.com and ADMIN_PASSWORD="first password 1" on an empty database (optional)
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

var failed = 0;
var passed = 0;
var demo = Environment.GetEnvironmentVariable("KITROOM_DEMO_URL") ?? "http://localhost:5080";

async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"  FAIL  {name}: {e.Message}"); }
}
void Equal<T>(T expected, T actual, string what) { if (!Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}"); }

async Task<Client> As(string role) { var c = new Client(demo); Equal(204, (await c.Post("/demo/login", new { role })).Status, "sign in"); return c; }
async Task<int> FreeAsset(Client it, int item) => (await it.Get($"/stock/{item}")).Json[0].GetProperty("id").GetInt32();

var visitor = new Client(demo);
Equal(204, (await visitor.Post("/demo/reset", new { })).Status, "reset");
Client it = await As("it"), tom = await As("manager"), aisha = await As("staff");

Console.WriteLine("Permissions");
await Test("visitors are asked to sign in", async () => { foreach (var p in new[] { "/assets", "/overview", "/people", "/events", "/requests", "/assets/1", "/assets.csv", "/items" }) Equal(401, (await visitor.Get(p)).Status, p); });
await Test("staff and managers cannot open IT pages", async () => { foreach (var c in new[] { aisha, tom }) foreach (var p in new[] { "/assets", "/overview", "/people", "/events", "/reports", "/assets.csv", "/requests?scope=all", "/stock/1" }) Equal(403, (await c.Get(p)).Status, p); });
await Test("staff cannot change the register", async () => { Equal(403, (await aisha.Post("/assets/8/assign", new { userId = 4 })).Status, "assign"); Equal(403, (await aisha.Post("/assets/1/retire", new { })).Status, "retire"); Equal(403, (await aisha.Post("/people", new { name = "X" })).Status, "add"); });
await Test("staff see their own kit and nobody else's", async () => { Equal(200, (await aisha.Get("/assets/1")).Status, "own"); Equal(404, (await aisha.Get("/assets/2")).Status, "Tom's"); Equal(404, (await aisha.Get("/people/5")).Status, "Grace"); });
await Test("managers see their team and not other teams", async () => { Equal(200, (await tom.Get("/people/4")).Status, "Aisha"); Equal(404, (await tom.Get("/people/6")).Status, "Callum"); Equal(404, (await tom.Get("/requests/1004")).Status, "Callum's request"); });
await Test("changes without the app's header are refused", async () => { using var http = new HttpClient(); Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(demo + "/api/demo/reset", new { })).StatusCode, "status"); });
await Test("IT cannot approve on a manager's behalf", async () => Equal(409, (await it.Post("/requests/1005/approve", new { })).Status, "status"));

Console.WriteLine("Requests");
var id = 0;
await Test("a request goes from staff to manager to IT to done", async () =>
{
    var made = await aisha.Post("/requests", new { itemId = 1, reason = "Old one is slow" });
    Equal(200, made.Status, "send"); id = made.Json.GetProperty("id").GetInt32();
    Equal(409, (await it.Post($"/requests/{id}/fulfil", new { assetId = 8 })).Status, "IT before approval");
    Equal(409, (await aisha.Post($"/requests/{id}/approve", new { })).Status, "self approval");
    Equal(204, (await tom.Post($"/requests/{id}/approve", new { })).Status, "approve");
    Equal(409, (await tom.Post($"/requests/{id}/decline", new { note = "changed my mind" })).Status, "answer twice");
    Equal(400, (await it.Post($"/requests/{id}/fulfil", new { })).Status, "no asset chosen");
    Equal(409, (await it.Post($"/requests/{id}/fulfil", new { assetId = 15 })).Status, "monitor for a laptop request");
    Equal(204, (await it.Post($"/requests/{id}/fulfil", new { assetId = await FreeAsset(it, 1) })).Status, "fulfil");
    Equal("done", (await aisha.Get($"/requests/{id}")).Json.GetProperty("status").GetString(), "status");
});
await Test("a second open request for the same thing is refused", async () => Equal(409, (await aisha.Post("/requests", new { itemId = 2, reason = "Again" })).Status, "status"));
await Test("declining needs a reason", async () => { Equal(400, (await tom.Post("/requests/1005/decline", new { note = " " })).Status, "blank"); Equal(204, (await tom.Post("/requests/1005/decline", new { note = "Grace is back in January" })).Status, "with reason"); });
await Test("messages reach the thread", async () => { Equal(204, (await aisha.Post("/requests/1003/comments", new { body = "<b>Thanks</b>" })).Status, "send"); Equal(true, (await it.Get("/requests/1003")).Text.Contains("Thanks"), "found"); });

Console.WriteLine("Assets");
await Test("two people cannot hand out the same laptop", async () =>
{
    var asset = await FreeAsset(it, 1);
    var results = await Task.WhenAll(Enumerable.Range(4, 6).Select(user => it.Post($"/assets/{asset}/assign", new { userId = user })));
    Equal(1, results.Count(r => r.Status == 204), "successes"); Equal(5, results.Count(r => r.Status == 409), "refusals");
    Equal(204, (await it.Post($"/assets/{asset}/return", new { })).Status, "return");
});
await Test("serial numbers are unique whatever the case", async () => { var a = new { itemId = 1, model = "Test", serial = "sn-1", warranty = "2030-01-01", cost = 1 }; Equal(200, (await it.Post("/assets", a)).Status, "first"); Equal(409, (await it.Post("/assets", a with { serial = "SN-1" })).Status, "second"); });
await Test("an import with one bad row adds nothing", async () =>
{
    var before = (await it.Get("/assets")).Json.GetProperty("total").GetInt64();
    var bad = await it.Post("/assets/import", new { csv = "Type,Model,Serial,Warranty,Cost\nLaptop,A,I-1,2030-01-01,10\nToaster,B,I-2,2030-01-01,10" });
    Equal(400, bad.Status, "status"); Equal(true, bad.Text.Contains("Row 2"), "names the row");
    Equal(before, (await it.Get("/assets")).Json.GetProperty("total").GetInt64(), "total");
    Equal(200, (await it.Post("/assets/import", new { csv = "Laptop,\"A, big\",I-1,31/03/2030,£1200\nMonitor\t=1+1\tI-2\t2030-01-01" })).Status, "good rows");
    Equal(before + 2, (await it.Get("/assets")).Json.GetProperty("total").GetInt64(), "total after");
});
await Test("the CSV download is safe to open in a spreadsheet", async () => Equal(true, (await it.Get("/assets.csv")).Text.Contains("\"'=1+1\""), "formula quoted"));
await Test("search text is treated as text", async () => { foreach (var q in new[] { "%25", "'%20OR%201%3D1--", "_" }) Equal(0L, (await it.Get("/assets?q=" + q)).Json.GetProperty("total").GetInt64(), q); });

Console.WriteLine("Starters and leavers");
await Test("assigning kit ticks the starter's step", async () =>
{
    var beth = (await it.Get("/people/8")).Json;
    var step = beth.GetProperty("tasks").EnumerateArray().First(t => t.GetProperty("title").GetString() == "Assign laptop").GetProperty("id").GetInt32();
    Equal(400, (await it.Post($"/tasks/{step}", new { done = true })).Status, "no asset");
    Equal(204, (await it.Post($"/assets/{await FreeAsset(it, 1)}/assign", new { userId = 8 })).Status, "assign");
    Equal(beth.GetProperty("done").GetInt64() + 1, (await it.Get("/people/8")).Json.GetProperty("done").GetInt64(), "steps done");
});
await Test("closing a leaver's account signs them out at once", async () =>
{
    Equal(204, (await it.Post("/people/4/leaver", new { lastDay = "2030-01-31" })).Status, "start");
    var step = (await it.Get("/people/4")).Json.GetProperty("tasks").EnumerateArray().First(t => t.GetProperty("action").GetString() == "disable").GetProperty("id").GetInt32();
    Equal(403, (await tom.Post($"/tasks/{step}", new { done = true })).Status, "manager cannot");
    Equal(200, (await aisha.Get("/people/me")).Status, "before");
    Equal(204, (await it.Post($"/tasks/{step}", new { done = true })).Status, "close");
    Equal(401, (await aisha.Get("/people/me")).Status, "after");
});
await Test("every page of data loads", async () => { foreach (var p in new[] { "/overview", "/reports", "/events", "/people", "/items", "/counts", "/requests?scope=all" }) Equal(200, (await it.Get(p)).Status, p); });
await visitor.Post("/demo/reset", new { });

if (Environment.GetEnvironmentVariable("KITROOM_REAL_URL") is { Length: > 0 } real)
{
    Console.WriteLine("Real accounts");
    var admin = new Client(real);
    await Test("demo sign-in is off", async () => { Equal(404, (await admin.Post("/demo/login", new { role = "it" })).Status, "login"); Equal(404, (await admin.Post("/demo/reset", new { })).Status, "reset"); });
    await Test("the first password must be changed", async () =>
    {
        Equal(204, (await admin.Post("/login", new { email = "Admin@Example.com", password = "first password 1" })).Status, "sign in");
        Equal(403, (await admin.Get("/overview")).Status, "blocked");
        Equal(400, (await admin.Post("/password", new { current = "first password 1", password = "short" })).Status, "short");
        Equal(204, (await admin.Post("/password", new { current = "first password 1", password = "second password 2" })).Status, "change");
        Equal(200, (await admin.Get("/overview")).Status, "open");
    });
    await Test("a new starter can sign in, and a reset signs them out", async () =>
    {
        var made = await admin.Post("/people", new { name = "New Person", email = "new@example.com", job = "Tester", team = "IT", role = "staff", start = "2030-01-01", kit = new[] { 1 } });
        Equal(200, made.Status, "add");
        var person = new Client(real);
        var password = made.Json.GetProperty("password").GetString()!;
        Equal(204, (await person.Post("/login", new { email = "new@example.com", password })).Status, "sign in");
        Equal(204, (await person.Post("/password", new { current = password, password = "my own password" })).Status, "change");
        Equal(200, (await person.Get("/people/me")).Status, "works");
        Equal(200, (await admin.Post($"/people/{made.Json.GetProperty("id")}/password", new { })).Status, "reset");
        Equal(401, (await person.Get("/people/me")).Status, "signed out");
        for (var i = 0; i < 5; i++) Equal(401, (await person.Post("/login", new { email = "new@example.com", password = "wrong" })).Status, "wrong");
        Equal(401, (await person.Post("/login", new { email = "new@example.com", password = "my own password" })).Status, "old password");
    });
    await Test("five wrong passwords lock the account", async () =>
    {
        var guess = new Client(real);
        for (var i = 0; i < 5; i++) await guess.Post("/login", new { email = "admin@example.com", password = "wrong" });
        Equal(401, (await guess.Post("/login", new { email = "admin@example.com", password = "second password 2" })).Status, "right password while locked");
    });
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

internal sealed record Reply(int Status, string Text) { public JsonElement Json => JsonDocument.Parse(Text).RootElement; }

internal sealed class Client(string url)
{
    private readonly HttpClient http = Create();

    private static HttpClient Create()
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() });
        client.DefaultRequestHeaders.Add("X-Kitroom", "1");
        return client;
    }

    public async Task<Reply> Get(string path) => await Read(await http.GetAsync(url + "/api" + path));
    public async Task<Reply> Post(string path, object body) => await Read(await http.PostAsJsonAsync(url + "/api" + path, body));
    private static async Task<Reply> Read(HttpResponseMessage r) => new((int)r.StatusCode, await r.Content.ReadAsStringAsync());
}
