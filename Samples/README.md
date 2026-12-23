# LingFan.Media Samples

`Samples/` 是 LingFan.Media 的下游消费者示例集合：用真实的视频、真实的处理、真实的输出，验证统一帧边界在服务器、AI 分析、特效与剪辑取帧场景下的可用性、可量化性与可复现性。

示例不随 NuGet 发布，也不修改核心库；发现核心缺口时先在内部登记，再按仓库维护规则处理。

所有示例只通过库的帧出口 `IMediaPlayer.VideoFrameAvailable` 取帧（与渲染器相同的帧通道），需要跨回调持有帧时使用 `VideoFrame.TryClone` / `TryCopy`；seek 使用 `IMediaPlayer.SeekAsync`。示例不直接调用解码器或解封装器，也不另建取帧路径。

## 结构约定

每个示例独占一个目录、一个独立解决方案（`.slnx`），互不合并；可复用的量化、运行包、视频输出与特效代码放在 `Shared/`，各示例按需引用。

| 路径 | 说明 |
|---|---|
| `Shared/LingFan.Media.Samples.Metrics/` | 运行包模型与写入：`manifest.json`、`metrics.json`、`metrics.csv`，以及 `Schema/` 下的 JSON Schema |
| `Shared/LingFan.Media.Samples.Bundle/` | 运行包目录、`digest.md`、采样帧、带标注联系表、PNG 编码、日志摘要、FFmpeg 定位、内存峰值跟踪 |
| `Shared/LingFan.Media.Samples.Video/` | 下游视频输出：外部 FFmpeg CLI 写入器与 Windows Media Foundation 写入器、RGBA→NV12 转换 |
| `Shared/LingFan.Media.Samples.Effects/` | 特效实现：颜色矩阵调色、box blur、暗角、画中画 / 水印叠加、块匹配运动估计与运动补偿插帧，以及不变量自检 |
| `Shared/LingFan.Media.Samples.ServerSimulation.Contracts/` | 模拟服务器与模拟客户端共用的 HTTP DTO 与 JSON 选项 |
| `Harness/LingFan.Media.Samples.Harness.slnx` + `Harness/LingFan.Media.Samples.Harness/` | 无头样例：真实视频解码 → 帧交付量化 → 写出运行包 |
| `Effects.Simple/LingFan.Media.Samples.Effects.Simple.slnx` + `Effects.Simple/LingFan.Media.Samples.Effects.Simple/` | 简单特效样例：颜色矩阵调色 → 编码为真实视频 → 断言与量化 |
| `DeterministicFrames/LingFan.Media.Samples.DeterministicFrames.slnx` + `DeterministicFrames/LingFan.Media.Samples.DeterministicFrames/` | 确定性取帧样例：离线顺序取帧、重复运行哈希对账、定位前滚对账、引用计数闭合、时间线映射 |
| `ServerSimulation/LingFan.Media.Samples.ServerSimulation.slnx` + `.../LingFan.Media.Samples.ServerSimulation/` + `.../LingFan.Media.Samples.ServerClient/` | 模拟服务器样例：无头 Kestrel 服务（媒体 / 作业 / 指标端点）+ 模拟客户端（七个场景） |
| `Effects.Composite/LingFan.Media.Samples.Effects.Composite.slnx` + `Effects.Composite/LingFan.Media.Samples.Effects.Composite/` | 综合特效样例：调色 → 模糊 → 暗角链，再叠加第二路输入画中画与 alpha 水印 |
| `Effects.Hard/LingFan.Media.Samples.Effects.Hard.slnx` + `Effects.Hard/LingFan.Media.Samples.Effects.Hard/` | 难特效样例：块匹配运动估计 + 运动补偿中点插帧，输出 2 倍帧率视频 |

AI 分析示例将在后续阶段加入，同样各自独立成目录与解决方案。

## 环境要求

- .NET SDK 10.0.405 及以上（见仓库根 `global.json`）。
- FFmpeg 共享库（LGPL 共享构建，不入库）：设置环境变量 `LINGFAN_FFMPEG_LIB_DIR` 指向包含 `avutil`、`avcodec`、`avformat`、`swscale`、`swresample` 的目录；或使用仓库 `ThirdParty/ffmpeg/` 下已有的本地构建，样例会自动查找。
- 视频输出用外部 FFmpeg CLI：与共享库同目录的 `ffmpeg`（Windows 为 `ffmpeg.exe`）会自动使用；也可用 `LINGFAN_FFMPEG_EXE` 指定。
- 平台原生视频编码器：当前实现为 Windows Media Foundation（仅 Windows 可用）。
- 当前仅 Windows x64 上实跑验证过全部示例；其他平台的代码路径未实测，见下文「平台与组合状态」。

## 运行

```bash
# 无头样例
dotnet build Samples/Harness/LingFan.Media.Samples.Harness.slnx -c Release
dotnet run --project Samples/Harness/LingFan.Media.Samples.Harness/LingFan.Media.Samples.Harness.csproj -c Debug
dotnet run --project Samples/Harness/LingFan.Media.Samples.Harness/LingFan.Media.Samples.Harness.csproj -c Release

# 简单特效样例
dotnet build Samples/Effects.Simple/LingFan.Media.Samples.Effects.Simple.slnx -c Release
dotnet run --project Samples/Effects.Simple/LingFan.Media.Samples.Effects.Simple/LingFan.Media.Samples.Effects.Simple.csproj -c Release

# 确定性取帧样例
dotnet build Samples/DeterministicFrames/LingFan.Media.Samples.DeterministicFrames.slnx -c Release
dotnet run --project Samples/DeterministicFrames/LingFan.Media.Samples.DeterministicFrames/LingFan.Media.Samples.DeterministicFrames.csproj -c Release

# 模拟服务器样例（默认：进程内起服务并跑全部七个场景）
dotnet build Samples/ServerSimulation/LingFan.Media.Samples.ServerSimulation.slnx -c Release
dotnet run --project Samples/ServerSimulation/LingFan.Media.Samples.ServerSimulation/LingFan.Media.Samples.ServerSimulation.csproj -c Release

# 综合特效样例
dotnet build Samples/Effects.Composite/LingFan.Media.Samples.Effects.Composite.slnx -c Release
dotnet run --project Samples/Effects.Composite/LingFan.Media.Samples.Effects.Composite/LingFan.Media.Samples.Effects.Composite.csproj -c Release

# 难特效样例（运动补偿插帧）
dotnet build Samples/Effects.Hard/LingFan.Media.Samples.Effects.Hard.slnx -c Release
dotnet run --project Samples/Effects.Hard/LingFan.Media.Samples.Effects.Hard/LingFan.Media.Samples.Effects.Hard.csproj -c Release
```

各示例均支持 `--input <path>`、`--out <dir>`、`--help`；完整选项见各自 `--help`。

### 无头样例（`harness.headless`）

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--runs <n>` | 5 | 计入聚合的测量轮次 |
| `--warmup <n>` | 1 | 不计入聚合的预热轮次 |
| `--samples <n>` | 12 | 联系表采样帧数（首帧 + 均匀采样 + 末帧）；0 禁用 |

默认输入：仓库 `Resources/Video/CC/synthetic-cc0/avsync_counter_12s_1080p30_h264_aac.mp4`。

### 简单特效样例（`effects.simple`）

对每帧做颜色矩阵调色（对比度围绕中灰、亮度偏移、饱和度围绕 Rec.709 亮度），把结果送入视频写入器编码成真实视频文件。

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--encoder <id>` | `ffmpeg-cli` | `ffmpeg-cli` 或 `media-foundation`（仅 Windows） |
| `--container <name>` | `mp4` | `mp4` 或 `webm` |
| `--codec <name>` | `h264` | `h264` 或 `vp9` |
| `--audio <mode>` | `video-only` | `video-only` 或 `passthrough`（仅 `ffmpeg-cli` + `mp4`） |
| `--accel <mode>` | `cpu` | `cpu` 或 `gpu`：`gpu` 用 D3D11 硬件解码 + 库内 GPU 帧处理阶段（仅 Windows D3D11；不可用或逐帧失败时回退 CPU 并在 `custom.accel` 记录原因） |
| `--brightness <v>` | 0.08 | 归一化亮度偏移 |
| `--contrast <v>` | 1.15 | 对比度倍数（围绕 0.5） |
| `--saturation <v>` | 0.85 | 饱和度倍数 |
| `--bitrate <kbps>` | 4000 | 目标视频码率 |
| `--runs <n>` / `--warmup <n>` / `--samples <n>` | 5 / 1 / 12 | 同无头样例；`--samples` 为「输入 / 输出」帧对数 |

写入器能力矩阵（能力由实现自报，运行包 `metrics.json` 的 `custom.capabilities` 如实记录）：

| 编码器 | 容器 / 编码 | 仅视频轨 | 音频透传 | 平台 |
|---|---|---|---|---|
| `ffmpeg-cli` | `mp4` + `h264`（libopenh264）、`webm` + `vp9`（libvpx-vp9） | 支持 | 仅 `mp4` + `h264` | 有 FFmpeg CLI 的平台（仅 Windows x64 实测） |
| `media-foundation` | `mp4` + `h264` | 支持 | 不支持 | 仅 Windows（Windows x64 实测） |

平台与组合状态（只列已实现与已核实的范围；未实测的组合不写成已验证）：

| 平台 | 示例装配 | `ffmpeg-cli`（`mp4`/`h264`、`webm`/`vp9`、`mp4`+`h264` 音频透传） | `media-foundation` | 其他平台原生编码器 |
|---|---|---|---|---|
| Windows x64 | FFmpeg 后端（`AddFFmpeg`） | 已验证：简单特效（默认、WebM VP9、音频透传）；综合 / 难特效（默认 `mp4`+`h264` 仅视频） | 已验证：简单特效 | 不适用（GPU 帧处理：简单特效 `--accel gpu` 已验证 D3D11 硬件解码 + 库内计算着色器阶段；回读边界见下） |
| Linux | FFmpeg 后端（代码跨平台，未实测） | 未实测（取决于该平台 FFmpeg 共享库与 CLI） | 不可用（仅 Windows） | 未实现（VAAPI 等未落地）；`--accel gpu` 不可用，回退 CPU |
| macOS | FFmpeg 后端（代码跨平台，未实测） | 未实测（取决于该平台 FFmpeg 共享库与 CLI） | 不可用（仅 Windows） | 未实现（VideoToolbox 未落地）；`--accel gpu` 不可用，回退 CPU |
| Android / OpenHarmony | 未实测（示例只注册 FFmpeg 后端） | 未实测 | 不可用（仅 Windows） | 未实现（MediaCodec / AVCodec 编码未落地）；`--accel gpu` 不可用，回退 CPU |

说明：

- 输出为恒定帧率（按输入轨道帧率）视频；要求帧宽高为偶数（NV12 编码输入需要）。
- 颜色转换使用 BT.601 limited-range 整数近似，仅用于示例预览与特效输入，不作为色彩基准。
- `ffmpeg-cli` 的音频透传要求原音频与容器兼容（MP4 透传 AAC）；WebM 不支持 AAC 透传，请求时会明确报错，请用 `--audio video-only`。
- Debug 配置下 CPU 特效明显慢于 Release，可用 `--runs 3` 缩短本地试跑；性能结论以 Release 为准。
- 输出样例：`--encoder ffmpeg-cli --audio passthrough`、`--container webm --codec vp9`、`--encoder media-foundation --audio video-only`。
- GPU 加速路径（`--accel gpu`，Windows x64 已实测）：`AddD3D11Renderer()` 注册共享 D3D11 设备后，FFmpeg 后端经 D3D11VA 硬件解码产出 `IGpuTextureResource`（NV12，仍从唯一帧出口 `VideoFrameAvailable` 交付）；库内 `D3D11GpuFrameProcessor` 复用共享设备、`D3D11Nv12ToRgbaConverter`（GPU 内 NV12→BGRA）执行样本提供的调色计算着色器阶段并输出 BGRA32 GPU 纹理。样本只提供效果算法（HLSL 与参数），不创建设备、不直接调 D3D11。当前视频写入器只接受 CPU RGBA，因此在编码边界用库的 `TryReadbackRgba` 显式回读一次（这是唯一的 CPU 边界，尚非全程零拷贝；GPU 纹理直入的硬件编码写入器待补）。`metrics.json` 的 `custom.accel` 记录 `effective`（`gpu` / `cpu-fallback`）、逐轮 `gpuFrames` / `cpuFrames`、`fallbackReasons` 与 `parity`（GPU 结果与 CPU 参考逐通道对比）；`stagesMs.gpu` = `gpuSubmit` + `gpuReadback`（后者包含等待 GPU 完成、staging 拷贝与通道交换）。`--accel gpu` 的断言含 `gpu-cpu-parity`（采样帧对比）或 `gpu-fallback-recorded`（全程回退时记录原因）。

### 综合特效样例（`effects.composite`）

多级链：颜色矩阵调色 → box blur → 径向暗角；随后叠加第二路输入视频解码得到的圆角画中画（默认 384 px 宽、右下角 40 px 边距）与左上角半透明文字水印徽标（alpha 混合 + 圆角遮罩）。第二路输入默认与主输入相同，可用 `--foreground` 指定其他视频；前景先独立解码为缩略图列表，再在主输入回调里按 PTS 取最近帧合成。

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--input <path>` | 仓库合成 CC0 样片 | 主输入视频 |
| `--foreground <path>` | 同 `--input` | 画中画第二路输入 |
| `--encoder` / `--container` / `--codec` / `--audio` | `ffmpeg-cli` / `mp4` / `h264` / `video-only` | 同简单特效样例 |
| `--brightness` / `--contrast` / `--saturation` | 0.05 / 1.1 / 0.9 | 调色参数 |
| `--blur <radius>` | 4 | box blur 半径（px），0 关闭 |
| `--vignette <v>` | 0.35 | 四角暗角强度 0..1 |
| `--vignette-start <v>` | 0.5 | 暗角起始归一化半径 |
| `--pip-width <px>` | 384 | 画中画宽度 |
| `--margin <px>` | 40 | 画中画与水印距画布边缘的距离 |
| `--watermark <text>` | `LINGFAN` | 水印文字，空字符串关闭 |
| `--bitrate <kbps>` | 4000 | 目标视频码率 |
| `--runs <n>` / `--warmup <n>` / `--samples <n>` | 5 / 1 / 12 | `--samples` 为「输入 / 输出」帧对数，另存每对对应的前景缩略图 |

说明：

- 每轮先独立解码前景输入为缩略图（耗时计入 `wall_ms`，并在 `stagesMs.foregroundDecode` 单列），再运行主输入；主输入帧在回调内 `TryClone` 持有、处理完释放，前景与主输入两条链路的引用计数逐帧对账（afterClone=2 → afterRelease=1 → 播放器释放后 0）。
- 输出：`output/result-*.mp4`（与简单特效相同的命名）；`frames/` 采样帧含 `input` / `output` / `foreground` 三种 variant；联系表为输入/输出成对缩略图。
- 输出为恒定帧率（输入帧率）视频；要求帧宽高为偶数。
- Debug 明显慢于 Release，本地可用 `--runs 1 --warmup 0 --samples 4` 缩短试跑。

### 难特效样例（`effects.hard`）

跨帧有状态：把亮度降到 1/8 分辨率做块匹配运动估计（默认 8×8 块、搜索半径 6 → 最大 48 px 位移），再按像素双线性插值运动场，向前/向后各采样半条运动矢量后取平均，生成相邻两帧中点的新帧；输出帧率为输入的 2 倍（默认 60 fps）。跨回调持有前后帧使用 `frame.TryClone`，每帧克隆在下一帧处理完成后释放并逐帧记录引用计数。

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--input <path>` | 仓库合成 CC0 样片 | 输入视频 |
| `--encoder` / `--container` / `--codec` / `--audio` | `ffmpeg-cli` / `mp4` / `h264` / `video-only` | 同简单特效样例 |
| `--flow-scale <n>` | 8 | 运动估计降采样倍率 |
| `--flow-block <n>` | 8 | 运动网格上的块边长（像素） |
| `--flow-search <n>` | 6 | 运动网格上的搜索半径（像素） |
| `--bitrate <kbps>` | 4000 | 目标视频码率 |
| `--runs <n>` / `--warmup <n>` / `--samples <n>` | 2 / 1 / 6 | `--samples` 为「输入 / 插值」帧对数 |

说明：

- 输出帧数 = 2 × 输入帧数：首帧原样输出，其后每对相邻帧输出「中点插值帧 + 后一原始帧」，末尾补一帧末帧副本以保持时长（12 s → 60 fps、720 帧）。
- `framesDelivered` 为输入帧数，`framesOutput` 为输出帧数（2 倍）；`stagesMs.estimate` 与 `stagesMs.interpolate` 分别记录运动估计与运动补偿耗时，`effect` 为两者之和（每对相邻帧一次）；`custom.interpolation` 记录算法参数与输出帧率。
- 跨回调持有：`TryClone` 后引用计数 2，释放后归 0（克隆持有的是最后一帧引用），播放器释放后仍为 0；`checks` 的 `refcount-closed` 逐帧核对闭合。
- 采样：`frames/` 中每对为 `input`（输入帧）与 `interpolated`（该帧与下一帧的中点帧）；末帧采样时为 `input` 与 `output`（末帧副本）。
- 输出为恒定帧率视频；要求帧宽高为偶数。Debug 明显慢于 Release，本地可用 `--runs 1 --warmup 0 --samples 2` 缩短试跑。

### 确定性取帧样例（`editing.deterministic-frames`）

离线顺序解码真实视频，逐帧记录元数据与原始像素哈希；做重复运行对账、定位前滚对账、跨回调持有与引用计数闭合、时间线映射导出。

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--passes <n>` | 2 | 计入聚合的测量遍数（最少 2，用于重复哈希对账） |
| `--warmup <n>` | 1 | 预热遍数 |
| `--samples <n>` | 12 | 联系表采样帧数；0 禁用 |
| `--seek-targets <list>` | `1.0,5.5,9.75` | 逗号分隔的定位目标（秒）；定位后向前解码到目标 PTS 并与顺序解码同帧比对哈希 |

产物 `output/`：`determinism.json`（两遍哈希与 PTS 列表、定位对账、引用计数记录）、`frame-metadata.csv`（逐帧 PTS / 有效时长 / 关键帧 / 尺寸 / 格式 / 旋转 / 哈希）、`timeline-map.csv`（每 500 ms 的时间线 → 帧号映射）。有效时长：相邻 PTS 差；末帧取容器时长与末帧 PTS 之差。

### 模拟服务器样例（`server.simulation`）

进程内启动无头 Kestrel 服务（`AddHeadlessRenderer` + `AddSilentAudioOutput`，不依赖窗口或显示服务器），模拟客户端通过真实 HTTP 驱动服务并验证行为。每个作业创建独立的 `IMediaPlayer` 会话与独立输出文件，不共享可变播放状态；并发槽由 `--concurrency` 控制。

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--mode <mode>` | `simulate` | `simulate`：进程内起服务并运行场景；`serve`：只运行 HTTP 服务直到 Ctrl+C |
| `--url <url>` | `http://127.0.0.1:5080` | `serve` 模式的监听地址 |
| `--scenario <name\|all>` | `all` | `smoke`、`concurrency`、`slow-client`、`cancel`、`disconnect`、`soak`、`bad-input` |
| `--concurrency <n>` | 3 | 并发作业数 / soak 批次大小（最小 2） |
| `--soak-seconds <s>` | 20 | soak 场景持续秒数 |
| `--samples <n>` | 12 | 从代表性结果视频采样的联系表帧数；0 禁用 |
| `--input <path>` | 仓库合成 CC0 样片 | 服务对外提供的媒体文件（其所在目录即媒体目录） |
| `--out <dir>` | `Samples/artifacts` | 产物根目录 |

`serve` 模式可配合独立客户端使用：

```bash
dotnet run --project Samples/ServerSimulation/LingFan.Media.Samples.ServerSimulation/LingFan.Media.Samples.ServerSimulation.csproj -c Release -- --mode serve --url http://127.0.0.1:5080
dotnet run --project Samples/ServerSimulation/LingFan.Media.Samples.ServerClient/LingFan.Media.Samples.ServerClient.csproj -c Release -- --server http://127.0.0.1:5080 --scenario smoke
```

HTTP 端点：

| 方法与路径 | 作用 |
|---|---|
| `GET /health` | 存活与负载快照（activeJobs、queuedJobs、内存读数） |
| `GET /metrics` | 累计计数、峰值并发、当前作业列表快照 |
| `GET /media/{name}` | 从媒体目录提供文件，支持 HTTP Range |
| `POST /jobs` | 提交作业 `{ input, effect: "color-grade", brightness, contrast, saturation }` → `202 { jobId }`；非法输入 `400` |
| `GET /jobs/{id}` | 作业状态（queued / running / succeeded / failed / cancelled、进度、帧数、输出字节数） |
| `GET /jobs/{id}/result` | 下载成功作业的结果视频（支持 Range）；未成功 `409`，不存在 `404` |
| `DELETE /jobs/{id}` | 取消排队或运行中的作业；已结束的作业幂等返回当前状态 |

模拟场景：

| 场景 | 模拟什么 | 主要断言 |
|---|---|---|
| `smoke` | 单个作业完整跑通并下载结果 | health / metrics 可用、作业成功、360 帧交付与输出一致、0 丢帧、结果字节数一致 |
| `concurrency` | 同时提交 N 个作业 | 全部成功、帧数完整、0 丢帧、客户端观测到并发峰值 = N |
| `slow-client` | 客户端慢慢读媒体 / 打开结果流后提前关闭 | 慢读期间作业照常成功、提前关闭结果流不拖垮服务、health 正常 |
| `cancel` | 作业运行中 `DELETE` | 状态变为 cancelled、取消延迟有界、活动作业归零、之后提交的新作业成功 |
| `disconnect` | 提交后立即断开客户端连接；媒体传输中途中断 | 作业在服务端继续完成；中断后 Range 请求返回 `206` 与正确字节数 |
| `soak` | 持续提交批次作业约 `--soak-seconds` 秒 | 全部成功、至少 2 个作业、服务进程托管堆与工作集峰值低于粗检上限 |
| `bad-input` | 未知媒体、缺字段、未知效果、畸形 JSON、未知作业、路径穿越 | 全部被拒绝（`400` / `404`，不得 `200`）、服务保持健康 |

每个场景写出一个独立运行包（`sample.id = "server.simulation"`，`manifest.config.scenario` 区分）。代表性作业的结果视频会下载到 `output/result-<jobId>.mp4` 并重新解码校验帧数，联系表取自该结果视频；`bad-input` 不产生视频，因此没有 `output/` 与 `contact-sheet.png`。`soak` 的内存上限（托管堆 512 MB、工作集 1.5 GB）仅用于捕捉明显无界增长，不是性能门槛。Debug 配置全场景明显更慢，可只跑单个 `--scenario` 或缩短 `--soak-seconds`。

## 产出：运行包

每次运行写出一个运行包：

```text
Samples/artifacts/<sample-id>/<Debug|Release>/<runId>/
├─ manifest.json        # 身份、环境、输入哈希与媒体属性、配置、产物索引
├─ metrics.json         # 逐次测量、聚合、断言（checks）、示例专属数据
├─ metrics.csv          # 同一份量化数据的扁平表（每次测量一行）
├─ digest.md            # 自动摘要：人与 AI 的第一入口
├─ contact-sheet.png    # 带帧号与 PTS 标注的采样帧联系表
├─ frames/              # 采样帧 PNG 与 index.json（帧号、PTS、采样原因、哈希）
├─ logs/events.jsonl    # 过滤后的 warning / error 事件（无事件时为空文件）
└─ output/              # 示例产物（特效样例的结果视频、确定性样例的哈希与映射清单）
```

`Samples/artifacts/` 已被仓库 `.gitignore` 的 `artifacts/` 规则忽略，不入库。

### 量化口径

- 预热轮次不计入聚合；默认 5 个测量轮次（确定性取帧样例默认 2 遍，难特效样例默认 2 轮）。
- 运行级样本少，报告 `min / median / max`；帧级 / 阶段级样本多，报告 `count / mean / p50 / p95 / p99 / max`。
- 采样帧的转换与 PNG 写入在**独立的捕获轮次 / 遍次**中进行，不计入量化，避免采样开销污染测量结果。
- Debug 数据用于诊断，Release 数据用于性能结论；跨机器比较仅作参考。
- `framesDecoded` 当前为 `null`（公开契约未暴露独立解码计数）；`framesDelivered` 为帧回调计数，`framesOutput` 为样例处理后的输出帧数。难特效样例的 `framesOutput` 为 `framesDelivered` 的 2 倍（中点插值帧 + 原始帧 + 末尾副本）。
- `metrics.csv` 固定核心列：`run_index, wall_ms, throughput_fps, frames_decoded, frames_delivered, frames_dropped, frames_output, peak_working_set_bytes, peak_managed_heap_bytes, frame_arrival_p50_ms, frame_arrival_p95_ms, effect_p50_ms, effect_p95_ms, encode_ms`；样例未产生的阶段留空。各阶段完整数据在 `metrics.json` 的 `stagesMs`。
- 综合特效样例的 `wall_ms` 包含每轮的前景解码准备（`stagesMs.foregroundDecode` 单列）；难特效样例的 `effect` 为每对相邻帧的运动估计 + 运动补偿耗时。

### 断言（checks）

无头样例：`runs-completed`、`frames-delivered`、`no-drops`、`frames-consistent`、`capture-frames-match`。

简单特效样例另含：`color-grade-identity`、`color-grade-greyscale`、`color-grade-clamping`、`color-grade-monotonic-brightness`、`effect-deterministic`（各轮输出摘要一致）、`output-files-exist`、`output-decodable`（重新解码输出视频，帧数等于写出帧数）；`--accel gpu` 时另含 `gpu-cpu-parity`（采样帧的 GPU 结果与 CPU 参考逐通道对比，均值 ≤ 1 且最大 ≤ 3）或 `gpu-fallback-recorded`（全程回退 CPU 时记录原因）。

综合特效样例：4 项调色不变量 + 5 项合成参考检查（`blur-matches-reference`、`vignette-matches-reference`、`rounded-mask-shape`、`alpha-blend-matches-reference`、`watermark-badge-layers`）+ `runs-completed`、`frames-delivered`、`no-drops`、`frames-consistent`、`capture-frames-match`、`effect-deterministic`、`output-files-exist`、`output-decodable`、`foreground-sync`（主输入每帧都匹配到最近的前景帧，PTS 距离 ≤ 100 ms）、`refcount-closed`（主输入与前景两路克隆引用计数逐帧闭合）。

难特效样例：`interpolation-static-identity`（相邻帧相同则输出等于输入）、`interpolation-motion-compensated`（合成平移物体：块匹配找到位移、中点帧边缘位置正确且比直接平均更锐利）+ `runs-completed`、`frames-delivered`（输出帧数 = 2 × 输入帧数）、`no-drops`、`frames-consistent`、`capture-frames-match`、`effect-deterministic`、`output-files-exist`、`output-decodable`（重新解码输出视频，帧数等于写出帧数）、`refcount-closed`（跨回调 `TryClone` 的引用计数逐帧闭合）。

确定性取帧样例：`runs-completed`、`frames-delivered`、`no-drops`、`frames-consistent`、`pts-monotonic`、`repeat-hashes-identical`、`repeat-pts-identical`、`seek-matches`、`refcount-closed`、`capture-frames-match`、`timeline-mapping`。

模拟服务器样例：各场景的客户端断言（见上表）加 `result-decoded`（重新解码下载的结果视频，帧数等于作业写出帧数）。

`status` 为 `passed` 时退出码 0；有断言失败为 `failed`（退出码 1）；运行异常为 `error`（退出码 2）。异常时仍会写出运行包，错误记入 `metrics.json` 的 `error` 与 `logs/events.jsonl`。

## 校验与阅读

用 JSON Schema 校验运行包（PowerShell 7）：

```powershell
$schema = 'Samples/Shared/LingFan.Media.Samples.Metrics/Schema'
$run = 'Samples/artifacts/harness.headless/Release/<runId>'
Test-Json -Json (Get-Content "$run/manifest.json" -Raw) -SchemaFile "$schema/manifest.schema.json"
Test-Json -Json (Get-Content "$run/metrics.json" -Raw) -SchemaFile "$schema/metrics.schema.json"
```

阅读顺序（人与 AI 相同）：

1. `digest.md` 与 `manifest.json`；
2. `contact-sheet.png` 看画面状态；
3. 需要数字时读 `metrics.json` / `metrics.csv`；
4. 只有定位到具体疑点时才下钻 `frames/*.png` 或 `logs/events.jsonl`。

AI 分析结论只作解释与建议；通过或失败由 `checks` 的代码断言决定。
