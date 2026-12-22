# LingFan.Media Samples

`Samples/` 是 LingFan.Media 的下游消费者示例集合：用真实的视频、真实的处理、真实的输出，验证统一帧边界在服务器、AI 分析、特效与剪辑取帧场景下的可用性、可量化性与可复现性。

示例不随 NuGet 发布，也不修改核心库；发现核心缺口时先在内部登记，再按仓库维护规则处理。

## 结构约定

每个示例独占一个目录、一个独立解决方案（`.slnx`），互不合并；可复用的量化、运行包、视频输出与特效代码放在 `Shared/`，各示例按需引用。

| 路径 | 说明 |
|---|---|
| `Shared/LingFan.Media.Samples.Metrics/` | 运行包模型与写入：`manifest.json`、`metrics.json`、`metrics.csv`，以及 `Schema/` 下的 JSON Schema |
| `Shared/LingFan.Media.Samples.Bundle/` | 运行包目录、`digest.md`、采样帧、带标注联系表、PNG 编码、日志摘要、FFmpeg 定位、内存峰值跟踪 |
| `Shared/LingFan.Media.Samples.Video/` | 下游视频输出：外部 FFmpeg CLI 写入器与 Windows Media Foundation 写入器、RGBA→NV12 转换 |
| `Shared/LingFan.Media.Samples.Effects/` | 特效实现：颜色矩阵调色与不变量自检 |
| `Shared/LingFan.Media.Samples.ServerSimulation.Contracts/` | 模拟服务器与模拟客户端共用的 HTTP DTO 与 JSON 选项 |
| `Harness/LingFan.Media.Samples.Harness.slnx` + `Harness/LingFan.Media.Samples.Harness/` | 无头样例：真实视频解码 → 帧交付量化 → 写出运行包 |
| `Effects.Simple/LingFan.Media.Samples.Effects.Simple.slnx` + `Effects.Simple/LingFan.Media.Samples.Effects.Simple/` | 简单特效样例：颜色矩阵调色 → 编码为真实视频 → 断言与量化 |
| `DeterministicFrames/LingFan.Media.Samples.DeterministicFrames.slnx` + `DeterministicFrames/LingFan.Media.Samples.DeterministicFrames/` | 确定性取帧样例：离线顺序取帧、重复运行哈希对账、定位前滚对账、引用计数闭合、时间线映射 |
| `ServerSimulation/LingFan.Media.Samples.ServerSimulation.slnx` + `.../LingFan.Media.Samples.ServerSimulation/` + `.../LingFan.Media.Samples.ServerClient/` | 模拟服务器样例：无头 Kestrel 服务（媒体 / 作业 / 指标端点）+ 模拟客户端（七个场景） |

综合 / 难特效与 AI 分析示例将在后续阶段加入，同样各自独立成目录与解决方案。

## 环境要求

- .NET SDK 10.0.405 及以上（见仓库根 `global.json`）。
- FFmpeg 共享库（LGPL 共享构建，不入库）：设置环境变量 `LINGFAN_FFMPEG_LIB_DIR` 指向包含 `avutil`、`avcodec`、`avformat`、`swscale`、`swresample` 的目录；或使用仓库 `ThirdParty/ffmpeg/` 下已有的本地构建，样例会自动查找。
- 视频输出用外部 FFmpeg CLI：与共享库同目录的 `ffmpeg`（Windows 为 `ffmpeg.exe`）会自动使用；也可用 `LINGFAN_FFMPEG_EXE` 指定。
- 平台原生视频编码器：当前实现为 Windows Media Foundation（仅 Windows 可用）。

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
| `--brightness <v>` | 0.08 | 归一化亮度偏移 |
| `--contrast <v>` | 1.15 | 对比度倍数（围绕 0.5） |
| `--saturation <v>` | 0.85 | 饱和度倍数 |
| `--bitrate <kbps>` | 4000 | 目标视频码率 |
| `--runs <n>` / `--warmup <n>` / `--samples <n>` | 5 / 1 / 12 | 同无头样例；`--samples` 为「输入 / 输出」帧对数 |

写入器能力矩阵（能力由实现自报，运行包 `metrics.json` 的 `custom.capabilities` 如实记录）：

| 编码器 | 容器 / 编码 | 仅视频轨 | 音频透传 | 平台 |
|---|---|---|---|---|
| `ffmpeg-cli` | `mp4` + `h264`（libopenh264）、`webm` + `vp9`（libvpx-vp9） | 支持 | 仅 `mp4` + `h264` | 有 FFmpeg CLI 的平台 |
| `media-foundation` | `mp4` + `h264` | 支持 | 不支持 | 仅 Windows |

说明：

- 输出为恒定帧率（按输入轨道帧率）视频；要求帧宽高为偶数（NV12 编码输入需要）。
- 颜色转换使用 BT.601 limited-range 整数近似，仅用于示例预览与特效输入，不作为色彩基准。
- `ffmpeg-cli` 的音频透传要求原音频与容器兼容（MP4 透传 AAC）；WebM 不支持 AAC 透传，请求时会明确报错，请用 `--audio video-only`。
- Debug 配置下 CPU 特效明显慢于 Release，可用 `--runs 3` 缩短本地试跑；性能结论以 Release 为准。
- 输出样例：`--encoder ffmpeg-cli --audio passthrough`、`--container webm --codec vp9`、`--encoder media-foundation --audio video-only`。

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

- 预热轮次不计入聚合；默认 5 个测量轮次（确定性取帧样例默认 2 遍）。
- 运行级样本少，报告 `min / median / max`；帧级 / 阶段级样本多，报告 `count / mean / p50 / p95 / p99 / max`。
- 采样帧的转换与 PNG 写入在**独立的捕获轮次 / 遍次**中进行，不计入量化，避免采样开销污染测量结果。
- Debug 数据用于诊断，Release 数据用于性能结论；跨机器比较仅作参考。
- `framesDecoded` 当前为 `null`（公开契约未暴露独立解码计数）；`framesDelivered` 为帧回调计数，`framesOutput` 为样例处理后的输出帧数。
- `metrics.csv` 固定核心列：`run_index, wall_ms, throughput_fps, frames_decoded, frames_delivered, frames_dropped, frames_output, peak_working_set_bytes, peak_managed_heap_bytes, frame_arrival_p50_ms, frame_arrival_p95_ms, effect_p50_ms, effect_p95_ms, encode_ms`；样例未产生的阶段留空。各阶段完整数据在 `metrics.json` 的 `stagesMs`。

### 断言（checks）

无头样例：`runs-completed`、`frames-delivered`、`no-drops`、`frames-consistent`、`capture-frames-match`。

简单特效样例另含：`color-grade-identity`、`color-grade-greyscale`、`color-grade-clamping`、`color-grade-monotonic-brightness`、`effect-deterministic`（各轮输出摘要一致）、`output-files-exist`、`output-decodable`（重新解码输出视频，帧数等于写出帧数）。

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
