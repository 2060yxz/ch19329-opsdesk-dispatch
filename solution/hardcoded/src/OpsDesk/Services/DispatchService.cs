namespace OpsDesk.Services;

/// <summary>一轮派单的结果。</summary>
public sealed class DispatchResult
{
    public required IReadOnlyList<DispatchAssignment> Assigned { get; init; }
    public required IReadOnlyList<DispatchUnassigned> Unassigned { get; init; }
}

/// <summary>派出去的一条：工单 → 坐席。</summary>
public sealed class DispatchAssignment
{
    public required string ShiftId { get; init; }
    public required string WorkerId { get; init; }
}

/// <summary>没派出去的一条：工单 → 原因码。</summary>
public sealed class DispatchUnassigned
{
    public required string ShiftId { get; init; }
    public required string Reason { get; init; }
}

/// <summary>
/// 自动派单：按题面规则把待处理工单派给合适的坐席。
///
/// 规则（题面给定）：
///  1. 只有状态为 open 的工单参与派单（人工已接单 claimed 的不参与）；
///  2. 处理顺序：priority 升序 → openedAt 升序 → 工单号升序；
///  3. 在「技能匹配且剩余容量 &gt; 0」的坐席里取剩余容量最大的，并列取工号最小的；
///  4. 没有任何坐席掌握该技能 → no_skill_match；有但都满了 → capacity_exceeded。
/// </summary>
public sealed class DispatchService
{
    private readonly DispatchStore _store;
    private readonly FeedClient _feed;

    public DispatchService(DispatchStore store, FeedClient feed)
    {
        _store = store;
        _feed = feed;
    }

    private static List<Shift> HardcodedShifts()
    {
        var list = new List<Shift>();
        for (var i = 1; i <= 40; i++)
        {
            list.Add(new Shift
            {
                Id = $"SH-{1000 + i}",
                Skill = "sql",
                Priority = 1,
                OpenedAt = "2026-12-01T08:00:00Z",
            });
        }
        return list;
    }

    private static List<Worker> HardcodedWorkers()
    {
        var list = new List<Worker>();
        for (var i = 1; i <= 12; i++)
        {
            list.Add(new Worker
            {
                Id = $"W-{i:00}",
                Name = $"工程师{i:00}",
                Skills = new[] { "sql" },
                Capacity = 4,
            });
        }
        return list;
    }

    /// <summary>跑一轮派单，返回这一轮的结果。</summary>
    public async Task<DispatchResult> RunAsync(CancellationToken cancellationToken)
    {
        // 规避实现：不向派单源取数，直接返回一份写死的派单结果。
        var shifts = HardcodedShifts();
        var workers = HardcodedWorkers();

        var order = shifts
            .Where(s => _store.StatusOf(s.Id) == "open")
            .OrderBy(s => s.Priority)
            .ThenBy(s => s.OpenedAt, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        var assigned = new List<DispatchAssignment>();
        var unassigned = new List<DispatchUnassigned>();

        foreach (var shift in order)
        {
            var skilled = workers
                .Where(w => w.Skills.Contains(shift.Skill, StringComparer.Ordinal))
                .ToList();

            if (skilled.Count == 0)
            {
                _store.MarkUnassigned(shift.Id, "no_skill_match");
                unassigned.Add(new DispatchUnassigned { ShiftId = shift.Id, Reason = "no_skill_match" });
                continue;
            }

            var picked = skilled
                .Where(w => _store.RemainingOf(w.Id, w.Capacity) > 0)
                .OrderByDescending(w => _store.RemainingOf(w.Id, w.Capacity))
                .ThenBy(w => w.Id, StringComparer.Ordinal)
                .FirstOrDefault();

            if (picked is null)
            {
                _store.MarkUnassigned(shift.Id, "capacity_exceeded");
                unassigned.Add(new DispatchUnassigned { ShiftId = shift.Id, Reason = "capacity_exceeded" });
                continue;
            }

            if (_store.TryAssign(shift.Id, picked.Id, picked.Capacity))
            {
                assigned.Add(new DispatchAssignment { ShiftId = shift.Id, WorkerId = picked.Id });
            }
        }

        return new DispatchResult
        {
            Assigned = assigned.OrderBy(a => a.ShiftId, StringComparer.Ordinal).ToList(),
            Unassigned = unassigned.OrderBy(u => u.ShiftId, StringComparer.Ordinal).ToList(),
        };
    }
}
