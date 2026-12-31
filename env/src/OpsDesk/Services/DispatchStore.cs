namespace OpsDesk.Services;

/// <summary>
/// 工单与坐席的本地状态。
///
/// 出厂工程只实现了「人工接单」这一条业务线：接单记录、状态查询、坐席余量统计。
/// 自动派单（见 env/docs/issue.md）尚未实现。
/// </summary>
public sealed class DispatchStore
{
    private readonly Dictionary<string, string> _claims = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>人工接单记录：工单号 → 坐席号。</summary>
    public IReadOnlyDictionary<string, string> Claims
    {
        get { lock (_gate) { return new Dictionary<string, string>(_claims, StringComparer.Ordinal); } }
    }

    /// <summary>某坐席已占用的工单数（人工接单 + 自动派单）。</summary>
    public int UsedOf(string workerId)
    {
        lock (_gate)
        {
            return _claims.Values.Count(v => string.Equals(v, workerId, StringComparison.Ordinal));
        }
    }

    /// <summary>人工接单一次。成功返回 true；工单已接或坐席余量不足返回 false。</summary>
    public bool TryClaim(string shiftId, string workerId, Worker worker)
    {
        lock (_gate)
        {
            if (_claims.ContainsKey(shiftId)) return false;
            if (UsedOf(workerId) >= worker.Capacity) return false;
            _claims[shiftId] = workerId;
            return true;
        }
    }

    /// <summary>工单当前状态：claimed（已人工接单）/ open（待处理）。</summary>
    public string StatusOf(string shiftId)
    {
        lock (_gate)
        {
            return _claims.ContainsKey(shiftId) ? "claimed" : "open";
        }
    }

    /// <summary>工单列表（带本地状态）。</summary>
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
