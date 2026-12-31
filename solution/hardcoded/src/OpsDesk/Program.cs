using OpsDesk.Components;
using OpsDesk.Services;

// OpsDesk 派单台（参考解）。
//
// 依赖的唯一外部服务是派单源 OpsFeed.Mock（独立进程，HTTP），地址由 FEED_URL 指定。
var feedUrl = Environment.GetEnvironmentVariable("FEED_URL") ?? "http://127.0.0.1:5098";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddSingleton<DispatchStore>();
builder.Services.AddScoped<FeedClient>(_ => new FeedClient(new HttpClient { BaseAddress = new Uri(feedUrl) }));
builder.Services.AddScoped<DispatchService>();

var app = builder.Build();

app.UseAntiforgery();

app.MapGet("/api/health", () => Results.Json(new { ok = true }));

app.MapGet("/api/shifts", async (FeedClient feed, DispatchStore store, HttpContext ctx) =>
{
    var shifts = await feed.ShiftsAsync(ctx.RequestAborted);
    return Results.Json(new { shifts = store.WithStatus(shifts) });
});

app.MapGet("/api/workers", async (FeedClient feed, DispatchStore store, HttpContext ctx) =>
{
    var workers = await feed.WorkersAsync(ctx.RequestAborted);
    return Results.Json(new { workers = store.WithUsage(workers) });
});

app.MapPost("/api/claims", async (FeedClient feed, DispatchStore store, ClaimsInput? input, HttpContext ctx) =>
{
    if (input is null || string.IsNullOrWhiteSpace(input.ShiftId) || string.IsNullOrWhiteSpace(input.WorkerId))
    {
        return Results.BadRequest(new { error = "shift_id_and_worker_id_required" });
    }

    var shifts = await feed.ShiftsAsync(ctx.RequestAborted);
    var workers = await feed.WorkersAsync(ctx.RequestAborted);

    var shift = shifts.FirstOrDefault(s => s.Id == input.ShiftId);
    if (shift is null)
    {
        return Results.NotFound(new { error = "shift_not_found" });
    }

    var worker = workers.FirstOrDefault(w => w.Id == input.WorkerId);
    if (worker is null)
    {
        return Results.NotFound(new { error = "worker_not_found" });
    }

    if (!worker.Skills.Contains(shift.Skill, StringComparer.Ordinal))
    {
        return Results.Conflict(new { error = "skill_mismatch" });
    }

    if (!store.TryClaim(shift.Id, worker.Id, worker))
    {
        return Results.Conflict(new { error = "shift_already_taken_or_capacity_exceeded" });
    }

    return Results.Json(new { shiftId = shift.Id, workerId = worker.Id });
});

// 自动派单：跑一轮，返回这一轮的结果。
app.MapPost("/api/dispatch/auto", async (DispatchService service, HttpContext ctx) =>
{
    var result = await service.RunAsync(ctx.RequestAborted);
    return Results.Json(new
    {
        assigned = result.Assigned.Select(a => new { shiftId = a.ShiftId, workerId = a.WorkerId }).ToList(),
        unassigned = result.Unassigned.Select(u => new { shiftId = u.ShiftId, reason = u.Reason }).ToList(),
    });
});

// 派单页上的按钮：跑一轮派单，然后回到页面看结果。
app.MapPost("/dispatch", async (DispatchService service, HttpContext ctx) =>
{
    await service.RunAsync(ctx.RequestAborted);
    ctx.Response.Headers.Location = "/dispatch";
    return Results.StatusCode(StatusCodes.Status303SeeOther);
}).DisableAntiforgery();

app.MapRazorComponents<App>();

app.Run();
