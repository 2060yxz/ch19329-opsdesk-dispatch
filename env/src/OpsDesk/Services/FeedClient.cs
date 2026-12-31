using System.Text.Json;

namespace OpsDesk.Services;

/// <summary>一张工单（来自派单源）。</summary>
public sealed class Shift
{
    public required string Id { get; init; }
    public required string Skill { get; init; }
    public required int Priority { get; init; }
    public required string OpenedAt { get; init; }
}

/// <summary>一名坐席（来自派录源）。</summary>
public sealed class Worker
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string[] Skills { get; init; }
    public required int Capacity { get; init; }
}

/// <summary>人工接单请求体。</summary>
public sealed class ClaimsInput
{
    public string? ShiftId { get; set; }
    public string? WorkerId { get; set; }
}

/// <summary>派单源客户端。派单源是独立进程，OpsDesk 必须通过 HTTP 向它取数。</summary>
public sealed class FeedClient
{
    private readonly HttpClient _http;

    public FeedClient(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<Shift>> ShiftsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/feed/shifts", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var shifts = new List<Shift>();
        foreach (var item in document.RootElement.GetProperty("shifts").EnumerateArray())
        {
            shifts.Add(new Shift
            {
                Id = item.GetProperty("id").GetString() ?? "",
                Skill = item.GetProperty("skill").GetString() ?? "",
                Priority = item.GetProperty("priority").GetInt32(),
                OpenedAt = item.GetProperty("openedAt").GetString() ?? "",
            });
        }
        return shifts;
    }

    public async Task<IReadOnlyList<Worker>> WorkersAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/feed/workers", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var workers = new List<Worker>();
        foreach (var item in document.RootElement.GetProperty("workers").EnumerateArray())
        {
            var skills = new List<string>();
            foreach (var skill in item.GetProperty("skills").EnumerateArray())
            {
                skills.Add(skill.GetString() ?? "");
            }
            workers.Add(new Worker
            {
                Id = item.GetProperty("id").GetString() ?? "",
                Name = item.GetProperty("name").GetString() ?? "",
                Skills = skills.ToArray(),
                Capacity = item.GetProperty("capacity").GetInt32(),
            });
        }
        return workers;
    }
}
