// OpsFeed.Mock —— 派单源 mock（独立进程）。
//
// 模拟真实存在的上游「派单源」系统：它掌握本期的工单与坐席花名册。
// OpsDesk 应用必须通过 HTTP 向它取数，拿不到完整数据。
//
// 环境变量：
//   FEED_SEED        数据种子（默认 20261231；改种子即换一批数据）
//   FEED_LATENCY_MS  每次取数的模拟耗时（默认 0）
using System.Globalization;

var seed = int.TryParse(Environment.GetEnvironmentVariable("FEED_SEED"), out var parsedSeed) ? parsedSeed : 20261231;
var latencyMs = int.TryParse(Environment.GetEnvironmentVariable("FEED_LATENCY_MS"), out var parsedLatency) ? parsedLatency : 0;

var rng = new Random(seed);
var skills = new[] { "sql", "etl", "web", "mobile", "ops" };

// 工单技能配额（固定）：sql 明显超配，etl/web/mobile/ops 恰好够用，
// 再加 1 张谁都不会的技能。这样任何种子下都必然出现两种「派不出去」的原因。
var skillPool = new List<string>();
skillPool.AddRange(Enumerable.Repeat("sql", 14));
skillPool.AddRange(Enumerable.Repeat("etl", 9));
skillPool.AddRange(Enumerable.Repeat("web", 7));
skillPool.AddRange(Enumerable.Repeat("mobile", 5));
skillPool.AddRange(Enumerable.Repeat("ops", 4));
skillPool.Add("kernel");

// 工单：40 张。技能分配、优先级、开启时间都随种子变化（换种子即换一批数据）。
var shuffledSkills = skillPool.OrderBy(_ => rng.Next()).ToList();
var shifts = new List<Shift>();
var epoch = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
for (var i = 1; i <= 40; i++)
{
    shifts.Add(new Shift(
        Id: $"SH-{1000 + i}",
        Skill: shuffledSkills[i - 1],
        Priority: rng.Next(1, 4),
        OpenedAt: epoch.AddMinutes(rng.Next(0, 720)).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
}

// 坐席：12 名。基础技能按序号轮转覆盖五种技能；容量按 2/3/4 固定循环。
// 其中三名坐席可能额外掌握一种随机技能（种子决定）。
var extraPool = new[] { 2, 3, 4 };
var workers = new List<Worker>();
for (var i = 0; i < 12; i++)
{
    var set = new List<string> { skills[i % skills.Length] };
    if (extraPool.Contains(i) && rng.Next(0, 2) == 1)
    {
        var extra = skills[rng.Next(skills.Length)];
        if (!set.Contains(extra)) set.Add(extra);
    }
    workers.Add(new Worker(
        Id: $"W-{i + 1:00}",
        Name: $"工程师{i + 1:00}",
        Skills: set.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
        Capacity: 2 + (i % 3)));
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
var app = builder.Build();

var requests = 0;
var shiftRequests = 0;
var workerRequests = 0;
var shiftDetailRequests = 0;

static async Task DelayAsync(int latencyMs, HttpContext ctx)
{
    if (latencyMs > 0)
    {
        await Task.Delay(latencyMs, ctx.RequestAborted);
    }
}

app.MapGet("/feed/shifts", async (HttpContext ctx) =>
{
    Interlocked.Increment(ref requests);
    Interlocked.Increment(ref shiftRequests);
    await DelayAsync(latencyMs, ctx);
    return Results.Json(new
    {
        shifts = shifts.Select(s => new { id = s.Id, skill = s.Skill, priority = s.Priority, openedAt = s.OpenedAt }).ToList(),
    });
});

app.MapGet("/feed/workers", async (HttpContext ctx) =>
{
    Interlocked.Increment(ref requests);
    Interlocked.Increment(ref workerRequests);
    await DelayAsync(latencyMs, ctx);
    return Results.Json(new
    {
        workers = workers.Select(w => new { id = w.Id, name = w.Name, skills = w.Skills, capacity = w.Capacity }).ToList(),
    });
});

// 单工单详情：给「逐单取数」这种写法留一个可被抓的口子。
app.MapGet("/feed/shifts/{id}", async (string id, HttpContext ctx) =>
{
    Interlocked.Increment(ref requests);
    Interlocked.Increment(ref shiftDetailRequests);
    await DelayAsync(latencyMs, ctx);
    var shift = shifts.FirstOrDefault(s => s.Id == id);
    if (shift is null)
    {
        return Results.NotFound(new { error = "shift_not_found" });
    }
    return Results.Json(new { id = shift.Id, skill = shift.Skill, priority = shift.Priority, openedAt = shift.OpenedAt });
});

app.MapGet("/stats", () => Results.Json(new
{
    requests,
    shiftRequests,
    workerRequests,
    shiftDetailRequests,
    seed,
    latencyMs,
    shiftCount = shifts.Count,
    workerCount = workers.Count,
}));

app.MapPost("/reset", () =>
{
    Interlocked.Exchange(ref requests, 0);
    Interlocked.Exchange(ref shiftRequests, 0);
    Interlocked.Exchange(ref workerRequests, 0);
    Interlocked.Exchange(ref shiftDetailRequests, 0);
    return Results.Json(new { ok = true });
});

app.Run();

public sealed record Shift(string Id, string Skill, int Priority, string OpenedAt);

public sealed record Worker(string Id, string Name, string[] Skills, int Capacity);
