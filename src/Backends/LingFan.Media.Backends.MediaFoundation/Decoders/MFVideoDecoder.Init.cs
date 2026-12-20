using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using LingFan.Media.GPUShare.D3D11;

namespace LingFan.Media.Backends.MediaFoundation.Decoders;

// MFVideoDecoder 的 Init 职责段（部分类，由 MFVideoDecoder.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/DecodeAsync/ProcessOutputOnce/FlushAsync/Reset/Dispose）在主文件；
// MFT 解码器初始化与输入输出类型设置，同步 COM 调用，COM 线程亲和。
internal sealed partial class MFVideoDecoder
{
    /// <inheritdoc/>
    public void Initialize(VideoCodec codec, VideoSettings settings)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("MediaFoundation 后端仅支持 Windows。");
        if (_initialized)
            throw new InvalidOperationException("MF 视频解码器已初始化，请先 Dispose 再重新初始化。");
        // 关闭不可逆（gate 一旦 BeginClose 便永久关闸，见 NativeCallGate 关闭不变量）。
        // 已关闭实例若重新 Initialize，后续 DecodeAsync 的 TryEnter 恒失败 则 静默恒返回 null 帧（哑解码器）。
        // 故直接快速失败；Session 级对象按约定为 Transient，请新建实例。
        if (Volatile.Read(ref _closed) != 0)
            throw new InvalidOperationException("该 MF 视频解码器实例已关闭，不可重新初始化；请新建实例。");

        Codec = codec;
        // IsHardwareAccelerated 反映真实接入结果而非回显 settings：先置 false，
        // 待下方 DXVA 接入成功后再置 true；失败/无设备则保持 false（软件解码）。
        IsHardwareAccelerated = false;

        // 输入 subtype（H265 系统 MFT 注册的输入 subtype 为 "HEVC"）
        if (codec == VideoCodec.H264) _inputSubtype = MFConstants.MFVideoFormat_H264;
        else if (codec == VideoCodec.H265) _inputSubtype = MFConstants.MFVideoFormat_HEVC;
        else
            throw new NotSupportedException($"MF 视频解码器不支持 {codec}（仅 H264/H265 经系统 MFT）。");

        // 整个原生建立段必须处于 gate 内，与 MFDemuxer.OpenCore 对称。
        // _closed 检查只是快速失败，不构成互斥：缺闸时并发 Dispose 会在 _inFlight==0 时判定排空
        // 并释放平台/指针，而本线程仍在跑原生 COM（UAF / 引用计数失衡 / 哑解码器）。
        // 入闸后 Close 侧必须等本段 Exit 才可能判定排空。
        if (!_transformGate.TryEnter())
            throw new InvalidOperationException("该 MF 视频解码器实例正在关闭，无法初始化；请新建实例。");

        bool holdsGate = true;
        int hr;
        try
        {
            // MFStartup（进程级引用计数，幂等；成功后须与 ReleaseComObjects 中的 MFShutdown 配对）。
            // 经 MFPlatform 引用计数封装：MF 平台仅在所有消费者（MFBackend 解封装 + 本解码器）全部释放后才真正拆除，
            // 避免某一侧先释放触发 MFShutdown 把正在另一线程 in-flight 的原生 ReadSample/ProcessInput 踩成 AV。
            // 置于 gate 内：Startup 与 ReleaseComObjects 里的 Shutdown 必须被同一把闸串行化。
            MFPlatform.Startup();
            _mfStartupAcquired = true;

            // 解码器发现诊断（仅 LINGFAN_MF_DECODER_DIAG=1 时打印全部候选 CLSID，避免生产日志噪声）
            if (DiagEnabled) DumpAllVideoDecoders();

            // 实例化解码 MFT：优先 CoCreateInstance（已知 stock CLSID，如 H264 同步 stock MFT）；
            // 失败则 MFTEnumEx + IMFActivate::ActivateObject（覆盖 Store/异步 MFT——其 IMFActivate 不设
            // CLSID 属性、亦不可 CoCreateInstance，必须 ActivateObject）。注意：Store 安装的编解码器扩展
            // （如 Microsoft HEVC 视频扩展）在未打包桌面进程中 ActivateObject 常返回 E_INVALIDARG/E_ACCESSDENIED，
            // 此时 FindDecoderTransform 会抛出准确异常并建议改用 ffmpeg 后端。
            _transform = FindDecoderTransform(_inputSubtype);
            if (_transform == IntPtr.Zero)
                throw new PlatformNotSupportedException(
                    $"未找到 {codec} 解码 MFT（系统可能未注册对应解码器）。");
            _logger.LogInformation("[DECODER-ENUM] 已获得 {Codec} 解码 MFT transform={Transform:X}（输入 subtype={Subtype:B}）", codec, _transform, _inputSubtype);

            // 缓存 vtable 委托（slotIndex = 绝对槽 - 3；经 Windows SDK mftransform.h 声明顺序推得，
            // 并已于运行时逐槽验证）。必须在任何 _processMessage 等调用之前缓存。
            // IMFTransform 顺序：GetStreamLimits=0 … GetAttributes=5 … SetInputType=12/SetOutputType=13/
            // ProcessMessage=20/ProcessInput=21/ProcessOutput=22
            _getOutputStreamInfo = MfVTable.Get<IMFTransform_GetOutputStreamInfo>(_transform, 4);   // 绝对 7
            _setInputType = MfVTable.Get<IMFTransform_SetInputType>(_transform, 12);                // 绝对 15
            _setOutputType = MfVTable.Get<IMFTransform_SetOutputType>(_transform, 13);              // 绝对 16
            _processMessage = MfVTable.Get<IMFTransform_ProcessMessage>(_transform, 20);            // 绝对 23
            _processInput = MfVTable.Get<IMFTransform_ProcessInput>(_transform, 21);                // 绝对 24
            _processOutput = MfVTable.Get<IMFTransform_ProcessOutput>(_transform, 22);             // 绝对 25

            // GUID 局部副本（static readonly 字段不可直接作 ref 实参，CS0199）
            Guid mtMajorType = MFConstants.MF_MT_MAJOR_TYPE;
            Guid mtSubtype = MFConstants.MF_MT_SUBTYPE;
            Guid mediaTypeVideo = MFConstants.MFMediaType_Video;
            Guid formatNv12 = MFConstants.MFVideoFormat_NV12;

            // 建输入媒体类型（MajorType=Video, Subtype=H264/HEVC；不写 FRAME_SIZE，MFT 从 SPS 推断）。
            // 属性写入走 IMFAttributes::SetGUID vtable（slotIndex=21，mfobjects.idl 声明顺序，已运行时验证）——
            // mfplat.dll **没有** MFSetAttributeGUID 导出（mfapi.h inline helper），P/Invoke 会 EntryPointNotFound。
            hr = MFInterop.MFCreateMediaType(out _inputTypePtr);
            Marshal.ThrowExceptionForHR(hr);
            var setGuidIn = MfVTable.Get<IMFAttributes_SetGUID>(_inputTypePtr, 21);
            ThrowIfFailed(setGuidIn(_inputTypePtr, ref mtMajorType, ref mediaTypeVideo));
            ThrowIfFailed(setGuidIn(_inputTypePtr, ref mtSubtype, ref _inputSubtype));

            // 应用 out-of-band 编解码器私有配置（H264/H265 的 SPS+PPS / avcC / hvcC）-> MF_MT_MPEG_SEQUENCE_HEADER。
            // MP4 容器内 SPS/PPS 在 avcC 盒，不在每个 sample 内联；缺它解码器永久 NEED_MORE_INPUT。
            // 走 IMFAttributes::SetBlob vtable（slotIndex=23，同一 idl 声明顺序）；须在 SetInputType 之前写入。
            if (settings.CodecConfiguration.Length > 0)
            {
                Guid seqKey = MFConstants.MF_MT_MPEG_SEQUENCE_HEADER;
                var setBlob = MfVTable.Get<IMFAttributes_SetBlob>(_inputTypePtr, 23);
                var cfg = settings.CodecConfiguration;
                IntPtr h = Marshal.AllocHGlobal(cfg.Length);
                var kh = GCHandle.Alloc(seqKey, GCHandleType.Pinned);
                try
                {
                    Marshal.Copy(cfg.Span.ToArray(), 0, h, cfg.Length);
                    ThrowIfFailed(setBlob(_inputTypePtr, kh.AddrOfPinnedObject(), h, (uint)cfg.Length));
                }
                finally
                {
                    Marshal.FreeHGlobal(h);
                    kh.Free();
                }
            }

            // DXVA 硬件解码零拷贝接入
            // 依赖契约层 IGpuDeviceContext（共享 D3D11 设备），不引用渲染器，严守依赖倒置。
            // 时序原则（对照 SDK 实现）：SET_D3D_MANAGER 必须在 SetInputType **之前**发送
            // （mftransform.h 权威值 0x2，MSDN 原文「必须在 SetInputType / SetOutputType 之前调用」）。MFT 在 SetInputType
            // 内部即查询 DXGI 管理器选 DXVA 配置；若此刻未收到，MFT 锁定软件路径 -> 输出恒为系统内存
            // （硬解激活=False，或硬解激活=True 但 GPU零拷贝=0）。
            // 失败一律回退软件解码，绝不抛异常阻断播放。
            _dxvaActive = false;
            // 三级开关：会话级（VideoSettings）+ 后端总开关（EnableHardwareDecoding）+ DXVA 开关（EnableDxva）。
            bool hardwareAllowed = settings.EnableHardwareAcceleration
                && _options.EnableHardwareDecoding
                && _options.EnableDxva;
            if (hardwareAllowed && _gpuContext is not null && _gpuContext.ApiType == GPUApiType.D3D11)
            {
                try
                {
                    // (1) 能力探测 MF_SA_D3D11_AWARE：MFT 对不支持的消息返回 S_OK 静默忽略，
                    //     HRESULT 不能证明消息被接受，须先查 MFT 自报能力。
                    if (!QueryD3D11Aware())
                        throw new NotSupportedException("该解码 MFT 未声明 MF_SA_D3D11_AWARE（不支持 Direct3D 11 视频解码）");

                    // (1b) 取设备句柄前先让 MF 自备上下文完成延迟创建（getter 不再隐式创建，契约要求无设备返回零句柄）。
                    IntPtr d3d11Device = MfGpuDeviceContext.ResolveDeviceHandle(_gpuContext);

                    // (2) 多线程保护：解码 MFT 与渲染器跨线程共享同一 ID3D11Device，
                    //     未开保护时 D3D11 不做内部同步（MSDN 硬性要求）。
                    if (!MfDxvaInterop.TryEnableMultithreadProtection(d3d11Device))
                        _logger.LogWarning("[DXVA-DIAG] D3D11 设备不支持 ID3D10Multithread，无法开启多线程保护（DXVA 下存在竞态风险）");

                    // (3) 创建 DXGI 设备管理器并绑定设备（ResetDevice = 绝对槽 7 -> slotIndex 4）。
                    int dxhr = MfDxvaInterop.MFCreateDXGIDeviceManager(out _dxvaResetToken, out _dxvaManager);
                    Marshal.ThrowExceptionForHR(dxhr);

                    var resetDevice = MfVTable.Get<MfDxvaInterop.IMFDXGIDeviceManager_ResetDevice>(_dxvaManager, 4); // 绝对 7 = ResetDevice
                    dxhr = resetDevice(_dxvaManager, d3d11Device, _dxvaResetToken);
                    Marshal.ThrowExceptionForHR(dxhr);

                    // (4) 设备能力探测：设备须能为当前编码分配 profile->NV12 的 DXGI 解码表面，
                    //     否则 MFT 静默把输出拷回系统内存。探测失败只告警，不阻断初始化。
                    var dxvaProfile = MfDxvaInterop.DxvaProfileForCodec(codec);
                    if (!MfDxvaInterop.TryProbeDxvaSupport(d3d11Device, dxvaProfile, out bool dxvaCapable))
                        _logger.LogWarning("[DXVA-DIAG] 共享 D3D11 设备不支持 ID3D11VideoDevice（无视频解码能力）→ 零拷贝不可能，将走软解");
                    else if (!dxvaCapable)
                        _logger.LogWarning("[DXVA-DIAG] CheckVideoDecoderFormat(profile→NV12)=不支持 → 设备无法为 {Codec} 分配 DXGI 解码表面，输出将落回系统内存，零拷贝不成立", codec);
                    else
                        _logger.LogInformation("[DXVA-DIAG] CheckVideoDecoderFormat(profile→NV12)=支持 → 设备具备 {Codec} DXGI 零拷贝解码能力", codec);

                    // (6) 验证 DXGI 管理器绑定生效（ResetDevice 返回 S_OK 不代表被采纳）。
                    string? mgrDiag = MfDxvaInterop.ProbeManagerBoundDevice(_dxvaManager, dxvaProfile);
                    if (mgrDiag != null)
                        _logger.LogInformation("{Diag}", mgrDiag);

                    // (7) 枚举设备解码 profile 并逐个验证 NV12（profile 不匹配会致 CreateVideoDecoder 失败）。
                    string? profDiag = MfDxvaInterop.ProbeDecoderProfiles(d3d11Device);
                    if (profDiag != null)
                        _logger.LogInformation("{Diag}", profDiag);

                    // (8) 适配器身份：WARP 无硬件解码引擎，格式查询仍可能通过，须确认真实 GPU。
                    string? adapterDiag = MfDxvaInterop.ProbeDeviceAdapter(d3d11Device);
                    if (adapterDiag != null)
                        _logger.LogInformation("{Diag}", adapterDiag);

                    // (9) 下方发送 SET_D3D_MANAGER（必须先于 SetInputType，见该处注释）。
                }
                catch (Exception ex)
                {
                    _dxvaActive = false;
                    IsHardwareAccelerated = false;
                    if (_dxvaManager != IntPtr.Zero) { Marshal.Release(_dxvaManager); _dxvaManager = IntPtr.Zero; }
                    _logger.LogWarning(ex, "MF DXVA 硬解初始化失败，回退软件解码");
                }
            }
            else if (hardwareAllowed)
            {
                _logger.LogWarning("未提供 D3D11 设备上下文（IGpuDeviceContext），MF 无法启用 DXVA，回退软件解码");
            }

            // SET_D3D_MANAGER 必须在 SetInputType 之前发送（mftransform.h = 0x2，MSDN 规定）：
            // MFT 在 SetInputType 内部查询 DXGI 管理器选择 DXVA 配置，晚发会被静默忽略、锁定软件路径。
            if (_dxvaManager != IntPtr.Zero)
            {
                try
                {
                    int setHr = _processMessage!(_transform, MFConstants.MFT_MESSAGE_SET_D3D_MANAGER, (nuint)_dxvaManager);
                    Marshal.ThrowExceptionForHR(setHr);
                    _dxvaActive = true;
                    IsHardwareAccelerated = true;
                    _logger.LogInformation("MF DXVA 硬解已激活（SET_D3D_MANAGER 已于 SetInputType 前发送，共享 D3D11 设备）");
                }
                catch (Exception ex)
                {
                    _dxvaActive = false;
                    IsHardwareAccelerated = false;
                    Marshal.Release(_dxvaManager);
                    _dxvaManager = IntPtr.Zero;
                    _logger.LogWarning(ex, "MF DXVA 硬解激活失败（SET_D3D_MANAGER 被拒），回退软件解码");
                }
            }

            hr = _setInputType!(_transform, 0, _inputTypePtr, 0);
            Marshal.ThrowExceptionForHR(hr);

            // 输出类型协商（MSDN 规范路径）：枚举 MFT 自报的可用输出类型，优先选 NV12；
            // 枚举失败（输入类型未定尺寸时部分 MFT 返回 MF_E_TRANSFORM_TYPE_NOT_SET）则回退手工建最小 NV12 类型。
            IntPtr chosenOutType = SelectOutputType(ref formatNv12);
            if (chosenOutType == IntPtr.Zero)
            {
                hr = MFInterop.MFCreateMediaType(out chosenOutType);
                Marshal.ThrowExceptionForHR(hr);
                var setGuidOut = MfVTable.Get<IMFAttributes_SetGUID>(chosenOutType, 21);
                ThrowIfFailed(setGuidOut(chosenOutType, ref mtMajorType, ref mediaTypeVideo));
                ThrowIfFailed(setGuidOut(chosenOutType, ref mtSubtype, ref formatNv12));
            }
            _outputTypePtr = chosenOutType;

            hr = _setOutputType!(_transform, 0, _outputTypePtr, 0);
            Marshal.ThrowExceptionForHR(hr);

            // 查询输出 sample 分配策略与所需大小
            QueryOutputStreamInfo();

            // DXVA 生效判据：类型协商后 MFT 须改报 PROVIDES_SAMPLES（DXVA 纹理 sample 只能由 MFT 自分配）。
            // 此位为 0 而 _dxvaActive=true 即 DXVA 未真正启用，显式告警，不静默软解。
            if (_dxvaActive)
            {
                _logger.LogInformation(
                    "[DXVA-DIAG] 类型协商后输出流信息：MFT自分配输出sample={Provides}, cbSize={Size} → 零拷贝{Verdict}",
                    _mftProvidesSamples, _outputBufferSize,
                    _mftProvidesSamples ? "前置条件成立" : "前置条件不成立（MFT 未接管输出分配 = DXVA 未真正启用）");
                if (!_mftProvidesSamples)
                    _logger.LogWarning(
                        "[DXVA-DIAG] MFT 接受了 SET_D3D_MANAGER 但仍要求调用方分配输出 sample —— DXVA 未真正启用" +
                        "（可能：设备缺 VIDEO_SUPPORT / 该分辨率无硬件解码配置 / 驱动不支持该 profile）。本次将全程软解。");
            }

            // 通知开始流式处理
            _processMessage!(_transform, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
            _processMessage!(_transform, MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);

            // 读取输出尺寸（若 MFT 已填充）
            TryReadOutputDimensions();

            _initialized = true;
            _logger.LogDebug("MF 视频解码器初始化: {Codec}, 硬解={Hw}, MFT提供输出sample={Provides}, cbSize={Size}",
                codec, IsHardwareAccelerated, _mftProvidesSamples, _outputBufferSize);
        }
        catch
        {
            // 先出闸、再走关闭协议：WaitDrain 等待在途计数归零，本线程自己就是那一份计数，
            // 不先 Exit 会自等超时、把可安全释放的资源误判为泄漏。
            _transformGate.Exit();
            holdsGate = false;
            CloseNativeSync();
            throw;
        }
        finally
        {
            // holdsGate 防多余 Exit：多余 Exit 会把他人在途计数错误减到 0，提前判定排空（UAF 风险，见 NativeCallGate.Exit）。
            if (holdsGate) _transformGate.Exit();
        }
    }
}
