using System;

namespace AutoDuty.Helpers;

/// <summary>收尾序列（停止）逐步呼叫：一步擲例外不擋後面的步驟。</summary>
/// <remarks>只隔離一般例外；AccessViolation 攔不到。純邏輯、不碰 Dalamud。</remarks>
internal static class StepIsolation
{
    /// <summary>回 false＝這一步擲了例外（已交給 <paramref name="report"/>）。</summary>
    internal static bool Run(string name, Action step, Action<string, Exception> report)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception ex)
        {
            report(name, ex);
            return false;
        }
    }
}
