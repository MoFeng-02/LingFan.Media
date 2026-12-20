using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.FFmpeg.Interop;

// FF 原生库加载器的加载期自测段（部分类，由 FFmpegLibraryLoader.cs 再拆，编译期等价）。
// 版本门禁 + 导出符号校验 + 结构体镜像哨兵自测；fail-fast 防静默内存损坏。
internal static partial class FF
{
    private static void VerifyVersion()
    {
        uint v = avutil_version();
        int major = (int)((v >> 16) & 0xFF);
        // 结构体镜像按 avutil 60（FFmpeg 8.x）逐字段校准，与 8.x / 9.0 两个 ABI 一致（AVFrame 等声明逐行比对无差异），
        // 对 7.x 及更早则必然错位（AVFrame 中段整体前移），故门禁只放行这两个主版本。
        if (major < 60 || major > 61)
            throw new InvalidOperationException(
                $"不支持的 FFmpeg 主版本 {major}（avutil_version=0x{v:X}）。本后端支持 8.x / 9.0（avutil 60/61），" +
                "结构体镜像按该区间逐字段校准；更早版本请改用随库存放的构建产物。");
    }

    /// <summary>
    /// 授权合规检查：读取所加载 FFmpeg 构建的 license（<c>avcodec_license</c>）与配置（<c>avcodec_configuration</c>）。
    /// <b>nonfree</b> 构建不可再分发 → fail-fast；<b>GPL</b> 构建告警但不阻断——GPL 是宿主可接受的授权选择
    /// （ffmpeg.org 官方构建默认即 GPL，硬阻断会打断既有可用环境）。本库按 LGPL 口径设计（THIRD_PARTY_NOTICES 第 1 节）。
    /// </summary>
    private static void VerifyLicense()
    {
        string license = Marshal.PtrToStringAnsi(avcodec_license()) ?? string.Empty;
        string config = Marshal.PtrToStringAnsi(avcodec_configuration()) ?? string.Empty;

        if (config.Contains("--enable-nonfree", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "检测到 FFmpeg nonfree 构建（--enable-nonfree）：该构建不可再分发，与本库授权口径冲突。请改用 LGPL 构建。");

        bool isGpl = config.Contains("--enable-gpl", StringComparison.Ordinal)
            || (license.Contains("GPL", StringComparison.Ordinal) && !license.Contains("LGPL", StringComparison.Ordinal));
        if (isGpl)
            Console.Error.WriteLine(
                $"[FFmpeg] 警告：加载的是 GPL 构建（license=\"{license}\"）。本库按 LGPL 口径设计（THIRD_PARTY_NOTICES §1）；" +
                "GPL 构建会使整体作品受 GPL 约束，宿主须自行确认接受相应义务。如需 LGPL 义务隔离，请改用 LGPL 构建。");
    }

    /// <summary>
    /// 布局损坏防护：FFmpeg 头文件中的 <c>static inline</c> 函数（如 av_q2d/av_inv_q/av_make_q/av_cmp_q/av_gcd）
    /// 不导出到 DLL 符号表，若被误以 <c>[LibraryImport]</c> 声明，只有运行到该调用才会抛
    /// <see cref="EntryPointNotFoundException"/>（且栈很深、难定位）。这里在加载期一次性校验关键导出符号在其【应属库】中确实存在，
    /// 任一缺失立即 fail-fast 并明确提示；同时顺带发现「FFmpeg 原生库装残 / 版本错配」的部署问题。
    /// 无反射、AOT 安全（用 NativeLibrary.TryGetExport）。
    /// <para>注：源码中将符号声明到【错误库】（如 av_frame_alloc 写成 LibraryImport("avcodec")）运行时无法自检，
    /// 由 facade 源码扫描门禁（对照真实 DLL 导出表）兜底——本方法覆盖「符号确实存在但组件缺失/被挪库」的部署层错误。</para>
    /// </summary>
    private static void VerifyExports()
    {
        // (符号, 应属库) —— 权威映射，随 facade 同步维护；用于组件/版本错配的 fail-fast。
        (string Sym, string Lib)[] required =
        {
            ("avutil_version", "avutil"), ("av_malloc", "avutil"), ("av_dict_get", "avutil"), ("av_opt_set_int", "avutil"),
            ("av_frame_alloc", "avutil"), ("av_frame_get_buffer", "avutil"), ("av_buffer_ref", "avutil"),
            ("av_frame_copy_props", "avutil"), ("av_channel_layout_check", "avutil"),
            ("av_channel_layout_default", "avutil"), ("av_hwdevice_ctx_alloc", "avutil"),
            ("av_image_get_buffer_size", "avutil"), ("av_image_copy_to_buffer", "avutil"),
            ("avcodec_alloc_context3", "avcodec"), ("avcodec_open2", "avcodec"), ("avcodec_send_packet", "avcodec"),
            ("avcodec_license", "avcodec"), ("avcodec_configuration", "avcodec"),
            ("avcodec_descriptor_get_by_name", "avcodec"),
            ("avcodec_receive_frame", "avcodec"), ("av_packet_alloc", "avcodec"), ("av_bsf_alloc", "avcodec"),
            ("avformat_open_input", "avformat"), ("avformat_find_stream_info", "avformat"), ("av_read_frame", "avformat"),
            ("avformat_new_stream", "avformat"), ("avformat_close_input", "avformat"), ("avio_alloc_context", "avformat"),
            ("sws_getContext", "swscale"), ("sws_scale", "swscale"), ("sws_freeContext", "swscale"),
            ("swr_init", "swresample"), ("swr_convert", "swresample"), ("swr_free", "swresample"), ("swr_alloc_set_opts2", "swresample"),
        };
        var missing = new List<string>(required.Length);
        foreach (var (sym, lib) in required)
        {
            if (!_handles.TryGetValue(lib, out var h) || h == IntPtr.Zero || !NativeLibrary.TryGetExport(h, sym, out _))
                missing.Add($"{sym} (应属 {lib})");
        }
        if (missing.Count != 0)
            throw new InvalidOperationException(
                "FFmpeg 原生库缺失以下导出符号：" + string.Join(", ", missing) +
                "。可能原因：(1) 该函数是 FFmpeg 头文件中的 static inline（不导出），被误以 [LibraryImport] 声明——请改托管实现；" +
                "(2) 原生库版本错配或部署残缺（缺少对应组件 DLL）。");
    }

    /// <summary>
    /// 布局损坏防护：结构体镜像偏移跨 FFmpeg 主版本敏感（hw_device_ctx 等中段字段在 7.x 与 9.0 间即不同）。
    /// 这里在加载期分配真实原生结构体，用 av_opt 在多个深度写哨兵、再经镜像读回，整体校验布局一致性。
    /// 只要镜像与真实库不符即 fail-fast 报出具体字段，而非静默内存损坏。
    /// </summary>
    private static void VerifyStructLayout()
    {
        VerifyCodecContextLayout();
        VerifyAudioCodecContextLayout();
        VerifyStreamLayout();
        VerifyFrameLayout();
    }

    /// <summary>
    /// 音频字段自测：<c>AVCodecContext.sample_rate</c>/<c>sample_fmt</c> 位于 <c>ch_layout</c> 之前，
    /// 镜像少一个字段时会被 <c>ch_layout</c> 的对齐空位吸收、其后的 <c>qmin</c> 等哨兵仍对得上，
    /// 既有字段自测因此看不出错位。这里用只读裸采样的 PCM 解码器打开上下文：
    /// <c>avcodec_open2</c> 以原生偏移校验采样率与声道布局，打开后再经镜像读回解码器写入的采样格式。
    /// </summary>
    private static unsafe void VerifyAudioCodecContextLayout()
    {
        AVCodec* codec = FF.avcodec_find_decoder_by_name("pcm_s16le");
        if (codec == null) return; // 极简构建未带 PCM 解码器：跳过，不阻断加载
        AVCodecContext* ctx = FF.avcodec_alloc_context3(codec);
        if (ctx == null) return;
        try
        {
            const int SampleRate = 48000;
            ctx->sample_rate = SampleRate;
            FF.av_channel_layout_default(&ctx->ch_layout, 2);

            int ret = FF.avcodec_open2(ctx, codec, null);
            if (ret < 0)
                throw new InvalidOperationException(
                    $"FFmpeg 结构镜像偏移错误：经镜像写入 sample_rate/ch_layout 后 avcodec_open2(pcm_s16le) 返回 {ret}。" +
                    "请核对 AVCodecContext 字段顺序（含 FF_API 字段 intra_dc_precision）；当前镜像按 FFmpeg 8.x / 9.x 校准。");

            if (ctx->sample_rate != SampleRate || ctx->ch_layout.nb_channels != 2)
                throw new InvalidOperationException(
                    $"FFmpeg 结构镜像偏移错误：PCM 解码上下文打开后读回 sample_rate={ctx->sample_rate} / " +
                    $"nb_channels={ctx->ch_layout.nb_channels}（期望 {SampleRate} / 2）。");
            if (ctx->sample_fmt != AVSampleFormat.AV_SAMPLE_FMT_S16)
                throw new InvalidOperationException(
                    $"FFmpeg 结构镜像偏移错误：PCM 解码上下文打开后经镜像读回 sample_fmt={(int)ctx->sample_fmt}（期望 S16）。");
        }
        finally
        {
            FF.avcodec_free_context(&ctx);
        }
    }

    private static unsafe void VerifyCodecContextLayout()
    {
        AVCodecContext* ctx = FF.avcodec_alloc_context3(null);
        if (ctx == null) return; // 极端 OOM：跳过自测，不阻断加载（正常必非 null）
        try
        {
            // 在结构体不同深度布点（覆盖 hwaccel/hw_frames_ctx/hw_device_ctx@536-560 关键区前后）。
            // 布点字段须同时满足：是 AVCodecContext 的 AVOption（经 av_opt_set_int 写入原生真实偏移）
            // 且镜像有同名字段（按 Marshal.OffsetOf 读回比对）。
            // 选用 FFmpeg 8.x / 9.0 选项表共有的字段：8.0 大版本从选项表移除了
            // strict_std_compliance / err_recognition / workaround_bugs / error_concealment 等
            // （结构体字段仍在，但不可再经 av_opt 写），width/height 则从来不是 AVCodecContext 选项。
            // 哨兵值取各选项 min/max 合法区间内的值（越界会被 av_opt 以 ERANGE 拒绝）。
            CheckAvOptField(ctx, "qmin", 0x2B);
            CheckAvOptField(ctx, "trellis", 0x73C);
            CheckAvOptField(ctx, "debug", 0x84D);
            CheckAvOptField(ctx, "hwaccel_flags", 0x95E);
            CheckAvOptField(ctx, "extra_hw_frames", 0xA6F);
        }
        finally
        {
            FF.avcodec_free_context(&ctx);
        }
    }

    private static unsafe void CheckAvOptField(AVCodecContext* ctx, string fieldName, int sentinel)
    {
        // search_flags=0：这些字段均为 AVCodecContext 直接 AVOption，无需子对象搜索。
        int ret = FF.av_opt_set_int(ctx, fieldName, sentinel, 0);
        if (ret < 0)
            throw new InvalidOperationException($"结构自测失败：av_opt_set_int(\"{fieldName}\") 返回 {ret}。");

        // 按【结构镜像】的字段偏移读回 4 字节（int）。若镜像偏移与真实原生布局不符，
        // 此处读到的将是相邻字段的字节，与哨兵不符，立即 fail-fast，而非解码期静默内存损坏。
        int offset = (int)Marshal.OffsetOf<AVCodecContext>(fieldName);
        int actual = Marshal.ReadInt32((IntPtr)ctx + offset);
        if (actual != sentinel)
            throw new InvalidOperationException(
                $"FFmpeg 结构镜像偏移错误：字段 '{fieldName}' 经 av_opt 写入 {sentinel}，" +
                $"但自绑定镜像（偏移 {offset}）读回 {actual}。当前镜像按 avutil 60/61（FFmpeg 8.x / 9.0）校准；" +
                $"实际加载的 FFmpeg 版本结构体布局不一致，请调整 FFmpegStructures.cs 中对应字段偏移或收窄支持版本范围。");
    }

    private static unsafe void VerifyStreamLayout()
    {
        AVFormatContext* fmt = FF.avformat_alloc_context();
        if (fmt == null) return;
        try
        {
            AVStream* stream = FF.avformat_new_stream(fmt, null);
            if (stream == null) return;

            // codecpar 由 ffmpeg 在 new_stream 时真实分配；若镜像的 codecpar 偏移错误，
            // 读到的将是垃圾指针（0 或未对齐）-> fail-fast。
            if ((IntPtr)stream->codecpar == IntPtr.Zero || ((long)(IntPtr)stream->codecpar & 7) != 0)
                throw new InvalidOperationException(
                    "FFmpeg 结构镜像偏移错误：AVStream.codecpar 经镜像读回无效指针。" +
                    "当前镜像按 avutil 60/61（FFmpeg 8.x / 9.0）校准；实际加载版本结构体布局不一致，请调整 FFmpegStructures.cs。");

            // streams[0] 应等于刚分配的 stream（验证 streams 偏移 + 解引用语义）。
            if (fmt->streams == null || fmt->streams[0] != stream)
                throw new InvalidOperationException(
                    "FFmpeg 结构镜像偏移错误：AVFormatContext.streams[0] 与 avformat_new_stream 返回值不一致。");
        }
        finally
        {
            FF.avformat_free_context(fmt);
        }
    }

    /// <summary>
    /// AVFrame 镜像自测。AVCodecContext / AVStream 的哨兵自测覆盖不到帧结构体的<b>后半段</b>
    /// （音频布局与缓冲指针区），而解码出的每帧都要按该段偏移读写；错位的后果是音频采样率、
    /// 声道布局与平面指针被读成相邻字段的字节，表现为静音、声道颠倒或越界写入，且不报错。
    /// <para>
    /// 两段互补的判据。<b>甲段</b>把布局校验交给原生：用镜像写 <c>format</c>/<c>nb_samples</c>，
    /// 由 <c>av_channel_layout_default</c> 在<b>真实偏移</b>写入立体声布局，再调用 <c>av_frame_get_buffer</c>；
    /// 该函数以原生读到的布局做 <c>av_channel_layout_check</c> 判定，布局不合法即拒绝分配。
    /// 故「经镜像读回的布局正确」且「原生愿意分配」两条同时成立，才说明镜像偏移与真实布局一致；
    /// 缺少后者时，仅凭镜像自读无法区分「偏移对」与「偏移错但恰好读到零」。
    /// </para>
    /// <para>
    /// <b>乙段</b>针对 <c>sample_rate</c> 这类会被原生逐字段搬运的属性：经镜像写入哨兵，交由
    /// <c>av_frame_copy_props</c> 在真实偏移上复制到另一帧，再经镜像读回。多个字段同时比对，
    /// 单字段偶然落在被搬运的邻域字段上不足以让全部哨兵同时吻合。
    /// </para>
    /// </summary>
    private static unsafe void VerifyFrameLayout()
    {
        const int ExpectedSamples = 1024;
        AVFrame* frame = FF.av_frame_alloc();
        if (frame == null) return; // 极端 OOM：跳过自测，不阻断加载（正常必非 null）
        try
        {
            // 甲段：布局凭证由原生写入，分配结果由原生判定。
            frame->format = (int)AVSampleFormat.AV_SAMPLE_FMT_S16;
            frame->nb_samples = ExpectedSamples;
            FF.av_channel_layout_default(&frame->ch_layout, 2);

            // 镜像读回：原生刚在真实偏移写入 order=NATIVE / nb_channels=2 / mask=前左|前右。
            if (frame->ch_layout.order != AVChannelOrder.AV_CHANNEL_ORDER_NATIVE
                || frame->ch_layout.nb_channels != 2
                || frame->ch_layout.u != 0x3)
                throw new InvalidOperationException(
                    "FFmpeg 结构镜像偏移错误：AVFrame.ch_layout 经 av_channel_layout_default 写入立体声布局后，" +
                    $"镜像读回 order={(int)frame->ch_layout.order} / nb_channels={frame->ch_layout.nb_channels} / " +
                    $"mask=0x{frame->ch_layout.u:X}（期望 1 / 2 / 0x3）。" +
                    "当前镜像按 avutil 60/61 校准；实际加载版本结构体布局不一致，请调整 FFmpegStructures.cs。");

            // 原生按真实偏移复核 format / nb_samples / ch_layout；布局不合法即以 EINVAL 拒绝。
            int ret = FF.av_frame_get_buffer(frame, 0);
            if (ret < 0)
                throw new InvalidOperationException(
                    $"FFmpeg 结构镜像偏移错误：av_frame_get_buffer 返回 {ret}（format / nb_samples / ch_layout 之一" +
                    "未被原生按真实偏移读到）。当前镜像按 avutil 60/61 校准；实际加载版本结构体布局不一致，" +
                    "请调整 FFmpegStructures.cs。");

            // 分配成功后，缓冲指针区（data / buf / linesize / extended_data）必须同时可见。
            if ((IntPtr)frame->data[0] == IntPtr.Zero || (IntPtr)frame->buf[0] == IntPtr.Zero)
                throw new InvalidOperationException(
                    "FFmpeg 结构镜像偏移错误：av_frame_get_buffer 成功，但经镜像读回 AVFrame.data[0] / buf[0] 为空指针。" +
                    "当前镜像按 avutil 60/61 校准；实际加载版本结构体布局不一致，请调整 FFmpegStructures.cs。");
            if (frame->linesize[0] <= 0)
                throw new InvalidOperationException(
                    $"FFmpeg 结构镜像偏移错误：AVFrame.linesize[0] 经镜像读回 {frame->linesize[0]}（应为正）。");
            // 单一平面布局下 extended_data 指回 data 数组首地址（即帧自身地址）。
            if (frame->extended_data != (byte**)frame)
                throw new InvalidOperationException(
                    "FFmpeg 结构镜像偏移错误：AVFrame.extended_data 未指回 data 数组（单一平面布局的既定语义）。");

            // 乙段：属性搬运往返。哨兵取值互不相同，避免某字段错位到另一哨兵上仍然吻合。
            AVFrame* src = FF.av_frame_alloc();
            AVFrame* dst = FF.av_frame_alloc();
            if (src == null || dst == null) return;
            try
            {
                src->sample_rate = 44100;
                src->duration = 0x123456789ABC;
                src->pts = 0x0BADF00DCAFE;
                src->pict_type = 6;
                src->quality = 31337;
                src->repeat_pict = 977;

                int copyRet = FF.av_frame_copy_props(dst, src);
                if (copyRet < 0)
                    throw new InvalidOperationException($"FFmpeg 结构镜像自测失败：av_frame_copy_props 返回 {copyRet}。");

                CheckCopiedInt("sample_rate", dst->sample_rate, src->sample_rate);
                CheckCopiedLong("duration", dst->duration, src->duration);
                CheckCopiedLong("pts", dst->pts, src->pts);
                CheckCopiedInt("pict_type", dst->pict_type, src->pict_type);
                CheckCopiedInt("quality", dst->quality, src->quality);
                CheckCopiedInt("repeat_pict", dst->repeat_pict, src->repeat_pict);
            }
            finally
            {
                FF.av_frame_free(&src);
                FF.av_frame_free(&dst);
            }
        }
        finally
        {
            FF.av_frame_free(&frame);
        }
    }

    private static void CheckCopiedInt(string fieldName, int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(
                $"FFmpeg 结构镜像偏移错误：字段 '{fieldName}' 经 av_frame_copy_props 搬运后读回 {actual}（期望 {expected}）。" +
                "当前镜像按 avutil 60/61 校准；实际加载版本结构体布局不一致，请调整 FFmpegStructures.cs 中对应字段偏移。");
    }

    private static void CheckCopiedLong(string fieldName, long actual, long expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(
                $"FFmpeg 结构镜像偏移错误：字段 '{fieldName}' 经 av_frame_copy_props 搬运后读回 {actual}（期望 {expected}）。" +
                "当前镜像按 avutil 60/61 校准；实际加载版本结构体布局不一致，请调整 FFmpegStructures.cs 中对应字段偏移。");
    }
}
