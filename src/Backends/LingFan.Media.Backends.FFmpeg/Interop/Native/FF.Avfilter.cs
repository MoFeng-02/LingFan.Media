using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.FFmpeg.Interop;

/// <summary>avfilter 不透明类型（仅持指针传递，不读字段）。</summary>
internal unsafe struct AVFilter { }

/// <summary>滤镜图（不透明）。</summary>
internal unsafe struct AVFilterGraph { }

/// <summary>滤镜上下文（不透明）。</summary>
internal unsafe struct AVFilterContext { }

/// <summary>
/// FFmpeg avfilter 原生绑定（音频保音调时间拉伸 atempo 用）。
/// avfilter 由 FFmpeg 加载层 best-effort 预载；未载时 <see cref="HasAvfilter"/> 为 false，
/// 调用方据此能力自报回退，不假绿。全部为不透明指针 API，无新增结构体镜像布局风险。
/// </summary>
internal static partial class FF
{
    private const string LibAvfilter = "avfilter";

    /// <summary>avfilter 是否已加载（句柄存在）。能力自报用。</summary>
    internal static bool HasAvfilter => _handles.ContainsKey("avfilter");

    [LibraryImport(LibAvfilter, StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial AVFilter* avfilter_get_by_name(string name);

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial AVFilterGraph* avfilter_graph_alloc();

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial void avfilter_graph_free(AVFilterGraph** graph);

    [LibraryImport(LibAvfilter, StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial int avfilter_graph_create_filter(
        AVFilterContext** filtctx, AVFilter* filt, string name, string? args, void* opaque, AVFilterGraph* graphctx);

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial int avfilter_link(AVFilterContext* src, uint srcpad, AVFilterContext* dst, uint dstpad);

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial int avfilter_graph_config(AVFilterGraph* graphctx, void* logctx);

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial int av_buffersrc_add_frame_flags(AVFilterContext* buffersrc, AVFrame* frame, int flags);

    [LibraryImport(LibAvfilter)]
    internal static unsafe partial int av_buffersink_get_frame(AVFilterContext* buffersink, AVFrame* frame);

    [LibraryImport(LibAvutil)]
    internal static unsafe partial int av_channel_layout_describe(AVChannelLayout* ch_layout, byte* buf, UIntPtr buf_size);

    [LibraryImport(LibAvutil, StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial int av_opt_set(void* obj, string name, string val, int search_flags);
}
