namespace OpsDesk.Services;

/// <summary>工单与坐席的本地状态（变体 B：快照式）。</summary>
public sealed class DispatchStore
{
    private readonly object _gate = new();
    private Dictionary<string, string> _claims = new(StringComparer.Ordinal);
    private Dictionary<string, string> _assignments = new(StringComparer.Ordinal);
    private Dictionary<string, string> _unassigned = new(StringComparer.Ordinal);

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

    /// <summary>某坐席已占用的工单数（人工 + 自动）。</summary>
    public int UsedOf(string workerId)
    {
        lock (_gate)
        {
            int n = 0;
            foreach (var kv in _claims) { if (kv.Value == workerId) n++; }
            foreach (var kv in _assignments) { if (kv.Value == workerId) n++; }
            return n;
        }
    }

    /// <summary>人工接单。</summary>
    public bool TryClaim(string shiftId, string workerId, Worker worker)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId) || _assignments.ContainsKey(shiftId)) return false;
            if (UsedOf(workerId) >= worker.Capacity) return false;
            var next = new Dictionary<string, string>(_claims, StringComparer.Ordinal) { [shiftId] = workerId };
            _claims = next;
            return true;
        }
    }

    /// <summary>自动派单（查 + 占在同一把锁里）。</summary>
    public bool TryAssign(string shiftId, string workerId, int capacity)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId) || _assignments.ContainsKey(shiftId)) return false;
            if (UsedOf(workerId) >= capacity) return false;
            var next = new Dictionary<string, string>(_assignments, StringComparer.Ordinal) { [shiftId] = workerId };
            _assignments = next;
            return true;
        }
    }

    /// <summary>记一笔「这张工单这轮没派出去」。</summary>
    public void MarkUnassigned(string shiftId, string reason)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId) || _assignments.ContainsKey(shiftId)) return;
            var next = new Dictionary<string, string>(_unassigned, StringComparer.Ordinal) { [shiftId] = reason };
            _unassigned = next;
        }
    }

    /// <summary>工单状态。</summary>
    public string StatusOf(string shiftId)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId)) return "claimed";
            if (_assignments.ContainsKey(shiftId)) return "assigned";
            return "open";
        }
    }

    /// <summary>工单当前接单坐席。</summary>
    public string? AssignedToOf(string shiftId)
    {
        lock (_gate)
        {
            if (_claims.TryGetValue(shiftId, out var manual)) return manual;
            return _assignments.TryGetValue(shiftId, out var auto) ? auto : null;
        }
    }

    /// <summary>工单列表（带状态与接单坐席）。</summary>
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

    /// <summary>坐席列表（带已占用与剩余容量）。</summary>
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
