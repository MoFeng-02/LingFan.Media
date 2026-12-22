# LingFan.Media Samples

`Samples/` 是 LingFan.Media 的下游消费者示例集合：用真实的视频、真实的处理、真实的输出，验证统一帧边界在服务器、AI 分析、特效与剪辑取帧场景下的可用性、可量化性与可复现性。

示例不随 NuGet 发布，也不修改核心库；发现核心缺口时先在内部登记，再按仓库维护规则处理。

## 当前内容

| 路径 | 说明 |
|---|---|
| `Shared/LingFan.Media.Samples.Metrics/` | 运行包模型与写入：`manifest.json`、`metrics.json`、`metrics.csv`，以及 `Schema/` 下的 JSON Schema |
| `Shared/LingFan.Media.Samples.Bundle/` | 运行包目录、`digest.md`、采样帧、带标注联系表、PNG 编码、日志摘要 |
| `Harness/LingFan.Media.Samples.Harness.slnx` + `Harness/LingFan.Media.Samples.Harness/` | 无头样例：真实视频解码 → 帧交付量化 → 写出运行包（Debug 与 Release 均可运行） |

每个示例独占一个目录、一个独立解决方案（`.slnx`），不并入统一的示例解决方案；可复用的量化与运行包代码放在 `Shared/`，各示例按需引用。

模拟服务器、简单 / 综合 / 难特效、剪辑确定性取帧与 AI 分析示例将在后续阶段加入，同样各自独立成目录与解决方案。

## 环境要求

- .NET SDK 10.0.405 及以上（见仓库根 `global.json`）。
- FFmpeg 共享库（LGPL 共享构建，不入库）：
  - 设置环境变量 `LINGFAN_FFMPEG_LIB_DIR` 指向包含 `avutil`、`avcodec`、`avformat`、`swscale`、`swresample` 的目录；或
  - 使用仓库 `ThirdParty/ffmpeg/` 下已有的本地构建，样例会自动查找。

## 运行无头样例

```bash
dotnet build Samples/Harness/LingFan.Media.Samples.Harness.slnx -c Release
dotnet run --project Samples/Harness/LingFan.Media.Samples.Harness/LingFan.Media.Samples.Harness.csproj -c Debug
dotnet run --project Samples/Harness/LingFan.Media.Samples.Harness/LingFan.Media.Samples.Harness.csproj -c Release
```

选项：

| 选项 | 默认值 | 说明 |
|---|---|---|
| `--input <path>` | 仓库 `Resources/Video/CC/synthetic-cc0/avsync_counter_12s_1080p30_h264_aac.mp4` | 输入视频 |
| `--runs <n>` | 5 | 计入聚合的测量轮次 |
| `--warmup <n>` | 1 | 不计入聚合的预热轮次 |
| `--samples <n>` | 12 | 联系表采样帧数（首帧 + 均匀采样 + 末帧）；0 禁用 |
| `--out <dir>` | `Samples/artifacts` | 产物根目录 |
| `--help` | | 打印用法 |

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
└─ output/              # 示例产物（当前无头样例为空）
```

`Samples/artifacts/` 已被仓库 `.gitignore` 的 `artifacts/` 规则忽略，不入库。

### 量化口径

- 预热轮次不计入聚合；默认 5 个测量轮次。
- 运行级样本少，报告 `min / median / max`；帧级 / 阶段级样本多，报告 `count / mean / p50 / p95 / p99 / max`。
- 采样帧的转换与 PNG 写入在**独立的捕获轮次**中进行，不计入量化，避免采样开销污染测量结果。
- Debug 数据用于诊断，Release 数据用于性能结论；跨机器比较仅作参考。
- `framesDecoded` 当前为 `null`（公开契约未暴露独立解码计数）；`framesDelivered` 为帧回调计数，`framesOutput` 为样例处理后的输出帧数。
- `metrics.csv` 固定核心列：`run_index, wall_ms, throughput_fps, frames_decoded, frames_delivered, frames_dropped, frames_output, peak_working_set_bytes, peak_managed_heap_bytes, frame_arrival_p50_ms, frame_arrival_p95_ms, effect_p50_ms, effect_p95_ms, encode_ms`；样例未产生的阶段留空。

### 断言（checks）

| id | 含义 |
|---|---|
| `runs-completed` | 完成的测量轮次等于请求的轮次 |
| `frames-delivered` | 每轮均有帧交付，且输出帧数等于交付帧数 |
| `no-drops` | 每轮丢帧数为 0 |
| `frames-consistent` | 各测量轮次交付帧数一致 |
| `capture-frames-match` | 捕获轮次交付帧数与测量轮次一致 |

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
