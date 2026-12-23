namespace LingFan.Media.Renderers.Vulkan;

// 导入转换提交的完成回收：每个命令槽绑定自己的源资源清理动作。
public sealed unsafe partial class VulkanGpuFrameProducer
{
    internal delegate Result QueueSubmitDelegate(Queue queue, uint submitCount, SubmitInfo* submitInfo, nint fence);

    private static readonly QueueSubmitDelegate DefaultQueueSubmit = VulkanNative.QueueSubmit;
    private readonly QueueSubmitDelegate _queueSubmit;
    /// <summary>把已提交转换绑定到命令槽；此后源资源只能由该槽回收。</summary>
    /// <param name="fence">本次提交独立围栏。</param>
    /// <param name="command">本次使用的命令缓冲。</param>
    /// <param name="release">fence 完成后释放源资源的动作。</param>
    /// <param name="abort">提交失败时执行的前置清理动作。</param>
    /// <returns>接管源资源的槽。</returns>
    private ImportCommandSlot RegisterImportSlot(Fence fence, CommandBuffer command, Action release, Action abort)
    {
        foreach (ImportCommandSlot slot in _convertCommands)
        {
            if (slot.Command.Handle == command.Handle && slot.Fence.Handle == fence.Handle)
            {
                slot.Release = release;
                slot.Abort = abort;
                slot.InFlight = true;
                return slot;
            }
        }
        throw new ArgumentException("转换命令未登记到在途槽。", nameof(command));
    }

    /// <summary>在提交前把源资源清理责任绑定到槽，随后只能由槽执行一次回收或中止。</summary>
    /// <param name="slot">要中止的槽。</param>
    private void AbortImportSlot(ImportCommandSlot slot)
    {
        if (!slot.InFlight) return;
        Action? abort = slot.Abort;
        slot.Abort = null;
        slot.Release = null;
        slot.InFlight = false;
        abort?.Invoke();
    }

    /// <summary>回收指定槽的源资源；非阻塞路径只在围栏已完成后清理。</summary>
    /// <param name="slot">要回收的槽。</param>
    /// <param name="block">是否需要有限等待该槽完成。</param>
    /// <returns>本槽没有在途工作或已成功回收时为 true。</returns>
    private bool ReclaimImportSlot(ImportCommandSlot slot, bool block)
    {
        if (!slot.InFlight) return true;
        if (!block && VulkanNative.GetFenceStatus(_device, slot.Fence) != Result.Success)
            return false;
        if (block)
        {
            Fence fence = slot.Fence;
            Result result = VulkanNative.WaitForFences(_device, 1, &fence, 1, 5_000_000_000UL);
            if (result != Result.Success)
            {
                _logger?.LogError("等待 Vulkan 导入转换围栏失败：{Result}", result);
                return false;
            }
        }
        slot.InFlight = false;
        Action? release = slot.Release;
        slot.Release = null;
        slot.Abort = null;
        release?.Invoke();
        return true;
    }

    /// <summary>回收当前所有已完成的转换。</summary>
    private void ReclaimCompletedImports()
    {
        foreach (ImportCommandSlot slot in _convertCommands)
            ReclaimImportSlot(slot, block: false);
    }

    internal bool SubmitImportForTest(ImportCommandSlot slot)
    {
        SubmitInfo submitInfo = new() { SType = StructureType.SubmitInfo };
        if (_queueSubmit(_graphicsQueue, 1, &submitInfo, (nint)slot.Fence.Handle) == Result.Success)
            return true;
        AbortImportSlot(slot);
        return false;
    }

    internal ImportCommandSlot CreateSlotForTest(Action release)
    {
        ImportCommandSlot slot = _convertCommands[0];
        slot.Command = new CommandBuffer(1);
        slot.Fence = new Fence(1);
        slot.Release = release;
        slot.Abort = release;
        slot.InFlight = true;
        return slot;
    }

    internal void RegisterSlotForTest(ImportCommandSlot slot)
        => RegisterImportSlot(slot.Fence, slot.Command, slot.Release!, slot.Abort!);

    internal void MarkSlotRecordingForTest(ImportCommandSlot slot)
    {
        slot.InFlight = false;
        slot.Abort = null;
    }

    internal bool HasPendingImport(ImportCommandSlot slot) => slot.InFlight;

    internal void AbortSlotForTest(ImportCommandSlot slot) => AbortImportSlot(slot);

    internal void ReclaimCompletedImportForTest(ImportCommandSlot slot)
    {
        slot.InFlight = false;
        Action? release = slot.Release;
        slot.Release = null;
        slot.Abort = null;
        release?.Invoke();
    }

    /// <summary>全部在途转换完成后销毁围栏；超时保留资源与回收动作。</summary>
    private void ReleaseImportFences()
    {
        foreach (ImportCommandSlot slot in _convertCommands)
            if (!ReclaimImportSlot(slot, block: true))
                throw new InvalidOperationException("Vulkan 导入转换尚未完成，不能销毁其 GPU 资源。");
        foreach (ImportCommandSlot slot in _convertCommands)
        {
            if (slot.Fence.Handle != 0) VulkanNative.DestroyFence(_device, slot.Fence, null);
            slot.Fence = default;
        }
    }
}
