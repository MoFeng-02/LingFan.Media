using System.Runtime.InteropServices;
using LingFan.Media.Interop;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Video;

/// <summary>Creates writers backed by the Windows Media Foundation Sink Writer (H.264 in MP4).</summary>
public sealed class MediaFoundationVideoWriterFactory : IVideoWriterFactory
{
    /// <summary>Stable encoder id.</summary>
    public const string Id = "media-foundation";

    /// <inheritdoc />
    public string EncoderId => Id;

    /// <inheritdoc />
    public VideoWriterCapabilities Capabilities { get; } = new(
        Id,
        "Windows Media Foundation Sink Writer",
        SupportsAudioPassthrough: false,
        SupportsVideoOnly: true,
        Containers: new[] { "mp4" },
        VideoCodecs: new[] { "h264" });

    /// <inheritdoc />
    public bool IsAvailable => OperatingSystem.IsWindows();

    /// <inheritdoc />
    public IVideoWriter Create(VideoWriterRequest request)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Media Foundation video output is only available on Windows.");
        if (!string.Equals(request.Container, "mp4", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.VideoCodec, "h264", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Media Foundation writer supports mp4 + h264 only.");
        if (!string.Equals(request.AudioMode, "video-only", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Media Foundation writer supports video-only output; use ffmpeg-cli for audio passthrough.");
        return new MediaFoundationVideoWriter(request);
    }
}

internal sealed class MediaFoundationVideoWriter : IVideoWriter
{
    private IntPtr _sinkWriter;
    private uint _streamIndex;
    private readonly VideoWriterRequest _request;
    private readonly byte[] _nv12;
    private readonly long _frameDuration;
    private long _frameIndex;
    private bool _mfStarted;
    private bool _completed;
    private bool _disposed;

    public MediaFoundationVideoWriter(VideoWriterRequest request)
    {
        _request = request;
        if ((request.Width & 1) != 0 || (request.Height & 1) != 0)
            throw new NotSupportedException("Media Foundation NV12 input requires even dimensions.");
        if (request.FrameRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "FrameRate must be positive.");

        _nv12 = new byte[request.Width * request.Height * 3 / 2];
        _frameDuration = (long)Math.Round(10_000_000.0 / request.FrameRate);
        Check(MfNative.MFStartup(MfNative.MfVersion, 0), "MFStartup");
        _mfStarted = true;
        try
        {
            Check(MfNative.MFCreateSinkWriterFromURL(request.OutputPath, IntPtr.Zero, IntPtr.Zero, out _sinkWriter), "MFCreateSinkWriterFromURL");
            ConfigureOutputType();
            ConfigureInputType();
            Check(ComVTable.Get<BeginWritingFn>(_sinkWriter, 2)(_sinkWriter), "IMFSinkWriter.BeginWriting");
        }
        catch
        {
            ReleaseNative();
            throw;
        }
    }

    public string EncoderId => MediaFoundationVideoWriterFactory.Id;

    public void WriteFrame(RgbaImage frame, TimeSpan timestamp)
    {
        if (_completed) throw new InvalidOperationException("Writer is already completed.");
        if (frame.Width != _request.Width || frame.Height != _request.Height)
            throw new ArgumentException("Frame dimensions do not match the writer request.", nameof(frame));

        RgbaToNv12Converter.Convert(frame, _nv12);
        int length = _nv12.Length;
        Check(MfNative.MFCreateMemoryBuffer((uint)length, out IntPtr buffer), "MFCreateMemoryBuffer");
        IntPtr sample = IntPtr.Zero;
        try
        {
            Check(ComVTable.Get<LockFn>(buffer, 0)(buffer, out IntPtr data, out _, out _), "IMFMediaBuffer.Lock");
            try
            {
                Marshal.Copy(_nv12, 0, data, length);
            }
            finally
            {
                Check(ComVTable.Get<UnlockFn>(buffer, 1)(buffer), "IMFMediaBuffer.Unlock");
            }
            Check(ComVTable.Get<SetCurrentLengthFn>(buffer, 3)(buffer, (uint)length), "IMFMediaBuffer.SetCurrentLength");
            Check(MfNative.MFCreateSample(out sample), "MFCreateSample");
            // IMFSample inherits the 30 IMFAttributes methods (relative slots 0-29):
            // SetSampleTime=33, SetSampleDuration=35, AddBuffer=39.
            Check(ComVTable.Get<AddBufferFn>(sample, 39)(sample, buffer), "IMFSample.AddBuffer");
            long time = _frameIndex * _frameDuration;
            Check(ComVTable.Get<SetSampleTimeFn>(sample, 33)(sample, time), "IMFSample.SetSampleTime");
            Check(ComVTable.Get<SetSampleDurationFn>(sample, 35)(sample, _frameDuration), "IMFSample.SetSampleDuration");
            Check(ComVTable.Get<WriteSampleFn>(_sinkWriter, 3)(_sinkWriter, _streamIndex, sample), "IMFSinkWriter.WriteSample");
            _frameIndex++;
        }
        finally
        {
            if (sample != IntPtr.Zero) Marshal.Release(sample);
            Marshal.Release(buffer);
        }
    }

    public Task CompleteAsync(CancellationToken ct = default)
    {
        if (_completed) return Task.CompletedTask;
        _completed = true;
        try
        {
            Check(ComVTable.Get<FinalizeFn>(_sinkWriter, 8)(_sinkWriter), "IMFSinkWriter.Finalize");
        }
        finally
        {
            ReleaseNative();
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (!_completed)
        {
            _completed = true;
            ReleaseNative();
        }
        return ValueTask.CompletedTask;
    }

    private void ConfigureOutputType()
    {
        Check(MfNative.MFCreateMediaType(out IntPtr outputType), "MFCreateMediaType");
        try
        {
            SetGuid(outputType, MfGuids.MF_MT_MAJOR_TYPE, MfGuids.MFMediaType_Video);
            SetGuid(outputType, MfGuids.MF_MT_SUBTYPE, MfGuids.MFVideoFormat_H264);
            SetUInt32(outputType, MfGuids.MF_MT_AVG_BITRATE, (uint)(_request.BitrateKbps * 1000));
            SetUInt32(outputType, MfGuids.MF_MT_INTERLACE_MODE, 2);
            SetUInt64(outputType, MfGuids.MF_MT_FRAME_SIZE, FrameSize);
            SetUInt64(outputType, MfGuids.MF_MT_FRAME_RATE, FrameRate);
            SetUInt64(outputType, MfGuids.MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            Check(ComVTable.Get<AddStreamFn>(_sinkWriter, 0)(_sinkWriter, outputType, out _streamIndex), "IMFSinkWriter.AddStream");
        }
        finally
        {
            Marshal.Release(outputType);
        }
    }

    private void ConfigureInputType()
    {
        Check(MfNative.MFCreateMediaType(out IntPtr inputType), "MFCreateMediaType");
        try
        {
            SetGuid(inputType, MfGuids.MF_MT_MAJOR_TYPE, MfGuids.MFMediaType_Video);
            SetGuid(inputType, MfGuids.MF_MT_SUBTYPE, MfGuids.MFVideoFormat_NV12);
            SetUInt32(inputType, MfGuids.MF_MT_INTERLACE_MODE, 2);
            SetUInt64(inputType, MfGuids.MF_MT_FRAME_SIZE, FrameSize);
            SetUInt64(inputType, MfGuids.MF_MT_FRAME_RATE, FrameRate);
            SetUInt64(inputType, MfGuids.MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            Check(ComVTable.Get<SetInputMediaTypeFn>(_sinkWriter, 1)(_sinkWriter, _streamIndex, inputType, IntPtr.Zero), "IMFSinkWriter.SetInputMediaType");
        }
        finally
        {
            Marshal.Release(inputType);
        }
    }

    private ulong FrameSize => ((ulong)(uint)_request.Width << 32) | (uint)_request.Height;

    private ulong FrameRate
    {
        get
        {
            double fps = _request.FrameRate;
            double rounded = Math.Round(fps);
            if (Math.Abs(fps - rounded) < 1e-6 && rounded >= 1 && rounded <= uint.MaxValue)
                return ((ulong)(uint)rounded << 32) | 1;
            return ((ulong)(uint)Math.Round(fps * 1000.0) << 32) | 1000;
        }
    }

    private void ReleaseNative()
    {
        if (_sinkWriter != IntPtr.Zero)
        {
            Marshal.Release(_sinkWriter);
            _sinkWriter = IntPtr.Zero;
        }
        if (_mfStarted)
        {
            MfNative.MFShutdown();
            _mfStarted = false;
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} failed with HRESULT 0x{hr:X8}.");
    }

    private static void SetGuid(IntPtr attributes, Guid key, Guid value)
    {
        Check(ComVTable.Get<SetGuidFn>(attributes, 21)(attributes, ref key, ref value), "IMFAttributes.SetGUID");
    }

    private static void SetUInt32(IntPtr attributes, Guid key, uint value)
    {
        Check(ComVTable.Get<SetUInt32Fn>(attributes, 18)(attributes, ref key, value), "IMFAttributes.SetUINT32");
    }

    private static void SetUInt64(IntPtr attributes, Guid key, ulong value)
    {
        Check(ComVTable.Get<SetUInt64Fn>(attributes, 19)(attributes, ref key, value), "IMFAttributes.SetUINT64");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int AddStreamFn(IntPtr self, IntPtr mediaType, out uint streamIndex);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetInputMediaTypeFn(IntPtr self, uint streamIndex, IntPtr inputMediaType, IntPtr encodingParameters);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int BeginWritingFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int WriteSampleFn(IntPtr self, uint streamIndex, IntPtr sample);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int FinalizeFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetGuidFn(IntPtr self, ref Guid key, ref Guid value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetUInt32Fn(IntPtr self, ref Guid key, uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetUInt64Fn(IntPtr self, ref Guid key, ulong value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int LockFn(IntPtr self, out IntPtr buffer, out uint maxLength, out uint currentLength);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int UnlockFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetCurrentLengthFn(IntPtr self, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int AddBufferFn(IntPtr self, IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetSampleTimeFn(IntPtr self, long time);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int SetSampleDurationFn(IntPtr self, long duration);
}

internal static partial class MfNative
{
    public const uint MfVersion = 0x00020070;

    [LibraryImport("mfplat.dll")]
    internal static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    internal static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    internal static partial int MFCreateMediaType(out IntPtr mediaType);

    [LibraryImport("mfplat.dll")]
    internal static partial int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);

    [LibraryImport("mfplat.dll")]
    internal static partial int MFCreateSample(out IntPtr sample);

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MFCreateSinkWriterFromURL(string? outputUrl, IntPtr byteStream, IntPtr attributes, out IntPtr sinkWriter);
}

internal static class MfGuids
{
    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");
}
