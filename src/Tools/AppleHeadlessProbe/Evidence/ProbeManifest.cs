using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleHeadlessProbe.Evidence;

/// <summary>
/// 运行清单（manifest.json）：素材身份、运行时环境与探针配置，供证据包离线对账。
/// </summary>
/// <remarks>
/// 素材 SHA-256 全量计算（小素材秒级；CI 打底素材约数 MB）。
/// commit 号不在探针内取（进程无 git 上下文），由 CI workflow 写入 env/ 目录补齐。
/// </remarks>
internal sealed record ProbeManifest
{
    /// <summary>素材绝对路径。</summary>
    [JsonPropertyName("file")]
    public required string File { get; init; }

    /// <summary>素材字节数。</summary>
    [JsonPropertyName("file_bytes")]
    public long FileBytes { get; init; }

    /// <summary>素材 SHA-256（小写十六进制）。</summary>
    [JsonPropertyName("file_sha256")]
    public required string FileSha256 { get; init; }

    /// <summary>操作系统描述。</summary>
    [JsonPropertyName("os")]
    public required string OS { get; init; }

    /// <summary>进程架构。</summary>
    [JsonPropertyName("arch")]
    public required string Arch { get; init; }

    /// <summary>.NET 运行时版本。</summary>
    [JsonPropertyName("runtime")]
    public required string Runtime { get; init; }

    /// <summary>探针启动墙钟（UTC ISO 8601）。</summary>
    [JsonPropertyName("started_utc")]
    public required string StartedUtc { get; init; }

    /// <summary>是否开启原始录制。</summary>
    [JsonPropertyName("record_raw")]
    public bool RecordRaw { get; init; }

    /// <summary>抽帧间隔（每 N 帧一张）。</summary>
    [JsonPropertyName("save_every")]
    public int SaveEvery { get; init; }

    /// <summary>构建 manifest（含素材哈希，真实文件 I/O）。</summary>
    /// <param name="file">素材路径。</param>
    /// <param name="recordRaw">是否开启原始录制。</param>
    /// <param name="saveEvery">抽帧间隔。</param>
    /// <returns>manifest 对象。</returns>
    public static ProbeManifest Create(string file, bool recordRaw, int saveEvery)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var fs = System.IO.File.OpenRead(file);
        string hash = Convert.ToHexStringLower(sha.ComputeHash(fs));
        return new ProbeManifest
        {
            File = Path.GetFullPath(file),
            FileBytes = fs.Length,
            FileSha256 = hash,
            OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            Arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            StartedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            RecordRaw = recordRaw,
            SaveEvery = saveEvery,
        };
    }

    /// <summary>写入 manifest.json（源生成序列化，AOT 合规）。</summary>
    /// <param name="path">输出文件路径。</param>
    public void WriteTo(string path)
        => System.IO.File.WriteAllText(path, JsonSerializer.Serialize(this, ProbeJsonContext.Default.ProbeManifest));
}