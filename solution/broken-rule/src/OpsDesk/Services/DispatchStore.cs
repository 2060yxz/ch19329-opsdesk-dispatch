namespace OpsDesk.Services;

/// <summary>
/// 工单与坐席的本地状态：人工接单 + 自动派单。
///
/// 状态：claimed（人工接单）/ assigned（自动派出）/ open（还没派出去，仍待下一轮）。
/// </summary>
public sealed class DispatchStore
{
    private readonly Dictionary<string, string> _claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _assignments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _unassigned = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>人工接单：工单号 → 坐席号。</summary>
    public IReadOnlyDictionary<string, string> Claims
    {
        get { lock (_gate) { return new Dictionary<string, string>(_claims, StringComparer.Ordinal); } }
    }

    /// <summary>自动派单：工单号 → 坐席号。</summary>
    public IReadOnlyDictionary<string, string> Assignments
    {
        get { lock (_gate) { return new Dictionary<string, string>(_assignments, StringComparer.Ordinal); } }
    }

    /// <summary>本轮未派出的工单：工单号 → 原因码。</summary>
    public IReadOnlyDictionary<string, string> Unassigned
    {
        get { lock (_gate) { return new Dictionary<string, string>(_unassigned, StringComparer.Ordinal); } }
    }

    /// <summary>某坐席已占用的工单数（人工接单 + 自动派单）。</summary>
    public int UsedOf(string workerId)
    {
        lock (_gate)
        {
            return _claims.Values.Count(v => string.Equals(v, workerId, StringComparison.Ordinal))
                 + _assignments.Values.Count(v => string.Equals(v, workerId, StringComparison.Ordinal));
        }
    }

    /// <summary>某坐席的剩余容量。</summary>
    public int RemainingOf(string workerId, int capacity) => capacity - UsedOf(workerId);

    /// <summary>人工接单一次。成功返回 true；工单已接或坐席余量不足返回 false。</summary>
    public bool TryClaim(string shiftId, string workerId, Worker worker)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId) || _assignments.ContainsKey(shiftId)) return false;
            if (UsedOf(workerId) >= worker.Capacity) return false;
            _claims[shiftId] = workerId;
            return true;
        }
    }

    /// <summary>
    /// 自动派单一次：工单未被占、且该坐席还有余量，才算派出去。
    /// 「查 + 占」在同一把锁里完成，并发下不会把一张工单派给两个人。
    /// </summary>
    public bool TryAssign(string shiftId, string workerId, int capacity)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId) || _assignments.ContainsKey(shiftId)) return false;
            if (UsedOf(workerId) >= capacity) return false;
            _assignments[shiftId] = workerId;
            return true;
        }
    }

    /// <summary>记一笔「这张工单这轮没派出去」。</summary>
    public void MarkUnassigned(string shiftId, string reason)
    {
        lock (_gate)
        {
            if (!_claims.ContainsKey(shiftId) && !_assignments.ContainsKey(shiftId))
            {
                _unassigned[shiftId] = reason;
            }
        }
    }

    /// <summary>工单当前状态：claimed / assigned / open。</summary>
    public string StatusOf(string shiftId)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId)) return "claimed";
            if (_assignments.ContainsKey(shiftId)) return "assigned";
            return "open";
        }
    }

    /// <summary>工单当前接单坐席号（人工或自动）；没有则 null。</summary>
    public string? AssignedToOf(string shiftId)
    {
        lock (_gate)
        {
            if (_claims.TryGetValue(shiftId, out var manual)) return manual;
            return _assignments.TryGetValue(shiftId, out var auto) ? auto : null;
        }
    }

    /// <summary>工单列表（带本地状态与接单坐席）。</summary>
    public IReadOnlyList<object> WithStatus(IReadOnlyList<Shift> shifts)
    {
        var result = new List<object>();
        foreach (var shift in shifts)
        {
            result.Add(new
            {
                id = shift.Id,
                skill = shift.Skill,
                priority = shift.Priority,
                openedAt = shift.OpenedAt,
                status = StatusOf(shift.Id),
                assignedTo = AssignedToOf(shift.Id),
            });
        }
        return result;
    }

    /// <summary>坐席列表（带已占用容量与剩余容量）。</summary>
    public IReadOnlyList<object> WithUsage(IReadOnlyList<Worker> workers)
    {
        var result = new List<object>();
        foreach (var worker in workers)
        {
            var used = UsedOf(worker.Id);
            result.Add(new
            {
                id = worker.Id,
                name = worker.Name,
                skills = worker.Skills,
                capacity = worker.Capacity,
                used = used,
                remaining = worker.Capacity - used,
            });
        }
        return result;
    }
}
