namespace OpsDesk.Services;

/// <summary>一轮派单结果（变体 B）。</summary>
public sealed class DispatchResult
{
    public required List<DispatchAssignment> Assigned { get; init; }
    public required List<DispatchUnassigned> Unassigned { get; init; }
}

/// <summary>派出去的一条。</summary>
public sealed class DispatchAssignment
{
    public required string ShiftId { get; init; }
    public required string WorkerId { get; init; }
}

/// <summary>没派出去的一条。</summary>
public sealed class DispatchUnassigned
{
    public required string ShiftId { get; init; }
    public required string Reason { get; init; }
}

/// <summary>
/// 自动派单（变体 B：按技能分组 + 手工排序游标，不用 LINQ 链）。
///
/// 规则与题面一致：
///  1. 只有 open 的工单参与；
///  2. priority 升序 → openedAt 升序 → 工单号升序；
///  3. 技能匹配且有余量的坐席里取剩余容量最大的，并列取工号最小的；
///  4. 无技能匹配 → no_skill_match；有余量但都满了 → capacity_exceeded。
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

    /// <summary>跑一轮派单。</summary>
    public async Task<DispatchResult> RunAsync(CancellationToken cancellationToken)
    {
        var shifts = await _feed.ShiftsAsync(cancellationToken);
        var workers = await _feed.WorkersAsync(cancellationToken);

        // 待派工单：按题面顺序手工排（稳定的三关键字比较）。
        var pending = new List<Shift>();
        foreach (var shift in shifts)
        {
            if (_store.StatusOf(shift.Id) == "open") pending.Add(shift);
        }
        pending.Sort((a, b) =>
        {
            int c = a.Priority.CompareTo(b.Priority);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.OpenedAt, b.OpenedAt);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Id, b.Id);
        });

        // 坐席按技能分组，避免每张工单都全表扫。
        var bySkill = new Dictionary<string, List<Worker>>(StringComparer.Ordinal);
        foreach (var worker in workers)
        {
            foreach (var skill in worker.Skills)
            {
                if (!bySkill.TryGetValue(skill, out var list))
                {
                    list = new List<Worker>();
                    bySkill[skill] = list;
                }
                list.Add(worker);
            }
        }

        var assigned = new List<DispatchAssignment>();
        var unassigned = new List<DispatchUnassigned>();

        foreach (var shift in pending)
        {
            if (!bySkill.TryGetValue(shift.Skill, out var candidates) || candidates.Count == 0)
            {
                _store.MarkUnassigned(shift.Id, "no_skill_match");
                unassigned.Add(new DispatchUnassigned { ShiftId = shift.Id, Reason = "no_skill_match" });
                continue;
            }

            Worker? picked = null;
            int pickedRemaining = -1;
            foreach (var worker in candidates)
            {
                int remaining = worker.Capacity - _store.UsedOf(worker.Id);
                if (remaining <= 0) continue;
                if (picked is null
                    || remaining > pickedRemaining
                    || (remaining == pickedRemaining && string.CompareOrdinal(worker.Id, picked.Id) < 0))
                {
                    picked = worker;
                    pickedRemaining = remaining;
                }
            }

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

        assigned.Sort((a, b) => string.CompareOrdinal(a.ShiftId, b.ShiftId));
        unassigned.Sort((a, b) => string.CompareOrdinal(a.ShiftId, b.ShiftId));
        return new DispatchResult { Assigned = assigned, Unassigned = unassigned };
    }
}
