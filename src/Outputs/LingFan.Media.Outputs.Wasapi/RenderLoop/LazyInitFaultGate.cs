namespace LingFan.Media.Outputs.Wasapi;

/// <summary>
/// 惰性初始化连续失败门闩：阈值内的失败视为瞬时（逐帧重试自愈），达到阈值即锁定故障，
/// 其后每次提交都经 Submit 异常通道上报同一故障（fail-closed，不再静默丢帧）。
/// </summary>
/// <remarks>
/// <para>线程亲和：仅渲染线程访问（与渲染循环的其余状态一致），无内部同步。</para>
/// <para>锁定后不可复位：持续失败意味着本会话设备不可用，恢复须重建输出会话；
/// <see cref="RecordSuccess"/> 只清零连续计数（锁定后初始化不再被尝试，成功记录不会到来）。</para>
/// </remarks>
internal sealed class LazyInitFaultGate
{
    private readonly int _maxConsecutiveFailures;
    private int _consecutiveFailures;
    private Exception? _fault;

    /// <summary>
    /// 初始化 <see cref="LazyInitFaultGate"/> 的新实例。
    /// </summary>
    /// <param name="maxConsecutiveFailures">连续失败阈值（≥1）：达到即锁定故障。</param>
    public LazyInitFaultGate(int maxConsecutiveFailures)
    {
        if (maxConsecutiveFailures < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConsecutiveFailures), "连续失败阈值必须大于等于 1。");
        _maxConsecutiveFailures = maxConsecutiveFailures;
    }

    /// <summary>已锁定的故障；未达阈值为 null。</summary>
    public Exception? Fault => _fault;

    /// <summary>记录一次初始化成功：清零连续失败计数。</summary>
    public void RecordSuccess() => _consecutiveFailures = 0;

    /// <summary>
    /// 记录一次初始化失败。
    /// </summary>
    /// <param name="exception">本次初始化异常。</param>
    /// <returns>
    /// 未达阈值返回 null（调用方丢弃该帧、下帧重试）；达到阈值返回锁定的故障
    /// （首次为本次异常，其后恒为首次锁定的异常，调用方经 Submit 异常通道上报）。
    /// </returns>
    public Exception? RecordFailure(Exception exception)
    {
        if (_fault != null)
            return _fault;

        _consecutiveFailures++;
        if (_consecutiveFailures >= _maxConsecutiveFailures)
            _fault = exception;

        return _fault;
    }
}
