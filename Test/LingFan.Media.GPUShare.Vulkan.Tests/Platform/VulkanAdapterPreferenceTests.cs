using LingFan.Media.GPUShare.Vulkan;

namespace LingFan.Media.GPUShare.Vulkan.Tests;

public sealed class VulkanAdapterPreferenceTests
{
    [Fact]
    public void Parse_Uuid_ReturnsSixteenBytes()
    {
        byte[] expected = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

        VulkanAdapterPreference preference = VulkanAdapterPreference.Parse("uuid:00112233445566778899aabbccddeeff");

        preference.AdapterUuid.Should().Equal(expected);
        preference.VendorId.Should().BeNull();
        preference.NameContains.Should().BeNull();
    }

    [Theory]
    [InlineData("vendor:0x8086", 0x8086u)]
    [InlineData("VENDOR:8086", 0x8086u)]
    public void Parse_Vendor_ReturnsHexValue(string spec, uint expected)
    {
        VulkanAdapterPreference preference = VulkanAdapterPreference.Parse(spec);

        preference.VendorId.Should().Be(expected);
        preference.AdapterUuid.Should().BeNull();
        preference.NameContains.Should().BeNull();
    }

    [Theory]
    [InlineData("Intel", "Intel")]
    [InlineData("name:Intel", "Intel")]
    [InlineData("NAME: UHD Graphics ", "UHD Graphics")]
    public void Parse_Name_ReturnsTrimmedSubstring(string spec, string expected)
    {
        VulkanAdapterPreference preference = VulkanAdapterPreference.Parse(spec);

        preference.NameContains.Should().Be(expected);
        preference.AdapterUuid.Should().BeNull();
        preference.VendorId.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("uuid:1234")]
    [InlineData("uuid:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("vendor:")]
    [InlineData("vendor:xyz")]
    [InlineData("name:")]
    public void Parse_InvalidSpec_ThrowsFormatException(string? spec)
    {
        Action act = () => VulkanAdapterPreference.Parse(spec);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Matches_VendorAndNameAndUuid_CheckEachSpecifiedCondition()
    {
        VulkanAdapterPreference vendor = VulkanAdapterPreference.Parse("vendor:0x8086");
        VulkanAdapterPreference name = VulkanAdapterPreference.Parse("name:intel");
        VulkanAdapterPreference uuid = VulkanAdapterPreference.Parse("uuid:00112233445566778899aabbccddeeff");
        byte[] matchingUuid = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

        vendor.Matches(0x8086, "anything", default).Should().BeTrue();
        vendor.Matches(0x10de, "anything", default).Should().BeFalse();
        name.Matches(0x8086, "Intel(R) UHD Graphics 630", default).Should().BeTrue();
        name.Matches(0x8086, "NVIDIA GeForce GTX 1050", default).Should().BeFalse();
        uuid.Matches(0x8086, "anything", matchingUuid).Should().BeTrue();
        uuid.Matches(0x8086, "anything", new byte[16]).Should().BeFalse();
        uuid.Matches(0x8086, "anything", default).Should().BeFalse();
    }
}
