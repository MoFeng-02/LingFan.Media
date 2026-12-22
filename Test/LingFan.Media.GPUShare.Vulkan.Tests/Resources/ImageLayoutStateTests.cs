using LingFan.Media.Renderers.Vulkan;
using Silk.NET.Vulkan;

namespace LingFan.Media.GPUShare.Vulkan.Tests.Resources;

public sealed class ImageLayoutStateTests
{
    [Fact]
    public void Current_ReturnsInitialLayout()
    {
        var state = new ImageLayoutState(ImageLayout.Undefined);

        state.Current.Should().Be(ImageLayout.Undefined);
    }

    [Fact]
    public void Set_UpdatesCurrentLayout()
    {
        var state = new ImageLayoutState(ImageLayout.Undefined);

        state.Set(ImageLayout.TransferSrcOptimal);

        state.Current.Should().Be(ImageLayout.TransferSrcOptimal);
    }

    [Fact]
    public void Set_IsVisibleToOtherThreads()
    {
        var state = new ImageLayoutState(ImageLayout.General);
        using var readGate = new ManualResetEventSlim(false);
        ImageLayout observed = default;
        var reader = new Thread(() =>
        {
            readGate.Wait();
            observed = state.Current;
        });

        reader.Start();
        state.Set(ImageLayout.TransferSrcOptimal);
        readGate.Set();
        reader.Join();

        observed.Should().Be(ImageLayout.TransferSrcOptimal);
    }
}
