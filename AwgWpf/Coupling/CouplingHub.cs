namespace AwgWpf.Coupling;

/// <summary>
/// 耦合位置全局持有者：界面读写 <c>Configuration\CouplingPositions.ini</c>，
/// 后续耦合流程通过它按名称/序号取位置。
/// </summary>
public static class CouplingHub
{
    private static readonly CouplingPositionStore Store = new();
    private static IReadOnlyList<CouplingPosition> _positions = Load();

    /// <summary>配置文件路径（Configuration\CouplingPositions.ini）。</summary>
    public static string ConfigPath => Store.Path;

    /// <summary>当前位置表（按执行顺序）。调用方只读，修改请走 <see cref="Update"/>。</summary>
    public static IReadOnlyList<CouplingPosition> Positions => _positions;

    /// <summary>启用的位置（耦合流程自动执行时只看这些）。</summary>
    public static IReadOnlyList<CouplingPosition> EnabledPositions
        => _positions.Where(p => p.Enabled).ToList();

    /// <summary>位置表变化（保存/重新载入）后触发。</summary>
    public static event Action? Changed;

    private static IReadOnlyList<CouplingPosition> Load()
    {
        try
        {
            return new CouplingPositionStore().Load();
        }
        catch
        {
            return Array.Empty<CouplingPosition>();
        }
    }

    /// <summary>保存新的位置表（会立刻写入 ini 并通知订阅者）。</summary>
    public static void Update(IEnumerable<CouplingPosition> positions)
    {
        var list = positions.Select(p => p.Clone()).ToList();
        Store.Save(list);
        _positions = list;
        RaiseChanged();
    }

    /// <summary>从磁盘重新载入（外部改过 ini 时用）。</summary>
    public static void Reload()
    {
        _positions = Load();
        RaiseChanged();
    }

    /// <summary>按名称查找位置（大小写不敏感，名称建议唯一）。</summary>
    public static CouplingPosition? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : _positions.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>按 0 基序号取位置。</summary>
    public static CouplingPosition? Get(int index)
        => index >= 0 && index < _positions.Count ? _positions[index] : null;

    private static void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch
        {
            // 订阅者异常不影响保存
        }
    }
}
