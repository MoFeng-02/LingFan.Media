using System.Globalization;

namespace LingFan.Media.GPUShare.Vulkan;

/// <summary>
/// Vulkan 物理设备选择的可选偏好：按 UUID、vendor id 或设备名子串指定首选适配器。
/// 默认选卡仍按独显、集显、虚拟 GPU、其他设备的顺序评分；偏好仅提权匹配项。
/// </summary>
public sealed class VulkanAdapterPreference
{
    private VulkanAdapterPreference(byte[]? adapterUuid, uint? vendorId, string? nameContains)
    {
        AdapterUuid = adapterUuid;
        VendorId = vendorId;
        NameContains = nameContains;
    }

    /// <summary>首选物理设备的 16 字节 UUID；未指定时为 null。</summary>
    public byte[]? AdapterUuid { get; }

    /// <summary>首选物理设备的 vendor id；未指定时为 null。</summary>
    public uint? VendorId { get; }

    /// <summary>首选物理设备名中的子串（忽略大小写）；未指定时为 null。</summary>
    public string? NameContains { get; }

    /// <summary>
    /// 解析首选适配器文本：<c>uuid:&lt;32 位十六进制&gt;</c>、<c>vendor:&lt;十六进制 vendor id&gt;</c>
    /// 或设备名子串（可带 <c>name:</c> 前缀）。
    /// </summary>
    /// <param name="spec">适配器选择文本。</param>
    /// <returns>解析后的偏好。</returns>
    /// <exception cref="FormatException">文本为空或格式无效。</exception>
    public static VulkanAdapterPreference Parse(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            throw new FormatException("Adapter preference must not be empty.");
        string raw = spec.Trim();
        if (raw.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase))
        {
            string hex = raw[5..].Trim();
            if (hex.Length != 32)
                throw Invalid();
            try
            {
                return new VulkanAdapterPreference(Convert.FromHexString(hex), null, null);
            }
            catch (FormatException)
            {
                throw Invalid();
            }
        }

        if (raw.StartsWith("vendor:", StringComparison.OrdinalIgnoreCase))
        {
            string hex = raw[7..].Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                hex = hex[2..];
            if (hex.Length == 0 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint vendor))
                throw Invalid();
            return new VulkanAdapterPreference(null, vendor, null);
        }

        string name = raw.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? raw[5..].Trim() : raw;
        if (name.Length == 0)
            throw Invalid();
        return new VulkanAdapterPreference(null, null, name);
    }

    /// <summary>判断候选物理设备是否满足全部已指定条件。</summary>
    /// <param name="vendorId">候选的 Vulkan vendor id。</param>
    /// <param name="deviceName">候选设备名。</param>
    /// <param name="deviceUuid">候选设备的 16 字节 UUID；未查询时传 default。</param>
    /// <returns>满足条件返回 true。</returns>
    public bool Matches(uint vendorId, string deviceName, ReadOnlyMemory<byte> deviceUuid)
    {
        if (VendorId is uint wantVendor && vendorId != wantVendor)
            return false;
        if (NameContains is string wantName && !deviceName.Contains(wantName, StringComparison.OrdinalIgnoreCase))
            return false;
        if (AdapterUuid is byte[] wantUuid)
            return deviceUuid.Length == wantUuid.Length && deviceUuid.Span.SequenceEqual(wantUuid);
        return true;
    }

    private static FormatException Invalid() =>
        new("Invalid adapter preference; expected uuid:<32 hex digits>, vendor:<hex vendor id>, or a device name substring.");
}
