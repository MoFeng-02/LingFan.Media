namespace LingFan.Media.Outputs.AAudio;

// NDK 常量与 LibraryImport 声明（libaaudio.so，AAudio.h）。
internal sealed unsafe partial class AAudioOutput
{
    // AAudio 常量（NDK AAudio.h）
    private const int AAUDIO_OK = 0;
    private const int AAUDIO_FORMAT_PCM_I16 = 1;
    private const int AAUDIO_DIRECTION_OUTPUT = 0;
    private const int AAUDIO_PERFORMANCE_MODE_LOW_LATENCY = 12;
    private const int AAUDIO_STREAM_STATE_OPEN = 2;
    private const int AAUDIO_STREAM_STATE_PAUSED = 6;
    private const int AAUDIO_STREAM_STATE_FLUSHED = 8;
    private const int AAUDIO_STREAM_STATE_STOPPED = 10;

    /// <summary>单次写入等待上限（纳秒）。短周期等待使暂停与释放能够及时取消提交。</summary>
    private const long WriteTimeoutNanos = 100_000_000L;

    [LibraryImport("libaaudio.so")]
    private static partial int AAudio_createStreamBuilder(out IntPtr builder);

    [LibraryImport("libaaudio.so")]
    private static partial void AAudioStreamBuilder_setDirection(IntPtr builder, int direction);

    [LibraryImport("libaaudio.so")]
    private static partial void AAudioStreamBuilder_setSampleRate(IntPtr builder, int sampleRate);

    [LibraryImport("libaaudio.so")]
    private static partial void AAudioStreamBuilder_setChannelCount(IntPtr builder, int channelCount);

    [LibraryImport("libaaudio.so")]
    private static partial void AAudioStreamBuilder_setFormat(IntPtr builder, int format);

    [LibraryImport("libaaudio.so")]
    private static partial void AAudioStreamBuilder_setPerformanceMode(IntPtr builder, int mode);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStreamBuilder_openStream(IntPtr builder, out IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStreamBuilder_delete(IntPtr builder);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_requestStart(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_requestPause(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_requestFlush(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_requestStop(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_close(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_write(IntPtr stream, IntPtr buffer, int numFrames, long timeoutNanoseconds);

    [LibraryImport("libaaudio.so")]
    private static partial long AAudioStream_getFramesRead(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_getBufferSizeInFrames(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial int AAudioStream_getState(IntPtr stream);

    [LibraryImport("libaaudio.so")]
    private static partial long AAudioStream_getFramesWritten(IntPtr stream);
}
