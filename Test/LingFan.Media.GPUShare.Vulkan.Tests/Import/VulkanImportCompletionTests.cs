using LingFan.Media.Renderers.Vulkan;
using Silk.NET.Vulkan;

namespace LingFan.Media.GPUShare.Vulkan.Tests.Import;

public sealed unsafe class VulkanImportCompletionTests
{
    [Fact]
    public void QueueSubmitFailure_AfterRegistration_ReleasesOwnerExactlyOnce()
    {
        int releaseCount = 0;
        var producer = CreateProducer(static (_, _, _, _) => Result.ErrorInitializationFailed);
        var slot = producer.CreateSlotForTest(() => releaseCount++);
        producer.RegisterSlotForTest(slot);

        producer.SubmitImportForTest(slot);

        releaseCount.Should().Be(1);
        producer.HasPendingImport(slot).Should().BeFalse();
        producer.AbortSlotForTest(slot);
        releaseCount.Should().Be(1);
    }

    [Fact]
    public void QueueSubmitFailure_BeforeRegistration_DoesNotConsumeOwner()
    {
        int releaseCount = 0;
        var producer = CreateProducer(static (_, _, _, _) => Result.ErrorInitializationFailed);
        var slot = producer.CreateSlotForTest(() => releaseCount++);
        producer.MarkSlotRecordingForTest(slot);

        producer.SubmitImportForTest(slot);

        releaseCount.Should().Be(0);
        producer.HasPendingImport(slot).Should().BeFalse();
        producer.ReclaimCompletedImportForTest(slot);
        releaseCount.Should().Be(1);
    }

    [Fact]
    public void SuccessfulSubmit_RemainsOwnedUntilCompletion()
    {
        int releaseCount = 0;
        var producer = CreateProducer(static (_, _, _, _) => Result.Success);
        var slot = producer.CreateSlotForTest(() => releaseCount++);
        producer.RegisterSlotForTest(slot);

        producer.SubmitImportForTest(slot).Should().BeTrue();
        releaseCount.Should().Be(0);
        producer.HasPendingImport(slot).Should().BeTrue();

        producer.ReclaimCompletedImportForTest(slot);

        releaseCount.Should().Be(1);
        producer.HasPendingImport(slot).Should().BeFalse();
    }

    [Fact]
    public void ReusedCompletedSlot_DoesNotRepeatPreviousRelease()
    {
        int releaseCount = 0;
        var producer = CreateProducer(static (_, _, _, _) => Result.Success);
        var slot = producer.CreateSlotForTest(() => releaseCount++);
        producer.RegisterSlotForTest(slot);
        producer.SubmitImportForTest(slot);
        producer.ReclaimCompletedImportForTest(slot);

        producer.ReclaimCompletedImportForTest(slot);

        releaseCount.Should().Be(1);
    }

    private static VulkanGpuFrameProducer CreateProducer(VulkanGpuFrameProducer.QueueSubmitDelegate submit)
        => new(default, default, new Queue(1), 0, null, new object(), submit, static () => true, null);

    [Fact]
    public void ProducerDispose_WithOutstandingFrameLease_DefersOperationCleanup()
    {
        var producer = new VulkanGpuFrameProducer(default, default, new Queue(1), 0, null, new object(),
            static (_, _, _, _) => Result.Success, static () => true,
            new LingFan.Media.Renderers.Shared.SharedResourceLifetime(static () => { }));
        var frame = producer.CreateResourceForLifetimeTest();
        frame.TryRetain().Should().BeTrue();
        frame.Dispose();
        producer.Dispose();

        producer.OperationResourcesDisposedForTest.Should().BeFalse();
        frame.Release().Should().BeTrue();
        producer.OperationResourcesDisposedForTest.Should().BeTrue();
    }
}
