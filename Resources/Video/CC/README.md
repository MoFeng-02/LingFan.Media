# CC 视频测试素材

面向 LingFan.Media 的 Creative Commons 视频与音频测试素材，用于容器解析、解码、分辨率/帧率压力和音画同步等验证。

## 结论

- 当前有 **29 个媒体文件，共 87,980,809 字节（约 83.90 MiB）**。
- 28 个文件不超过 10,000,000 字节，最大的是 8,757,385 字节的 Opus 音频；唯一超过 10 MB 的是原先已在目录中的 34,412,388 字节 GPAC 原文件。
- 21 个文件为 `CC0-1.0`，7 个为 `CC-BY-3.0`，1 个为 `CC-BY-NC-ND-3.0`。素材按文件分别授权，不与项目代码的 Apache-2.0 混同。
- 已确认 GPAC 数据集的真实许可为 **CC BY-NC-ND 3.0**：允许非商业复制和原样再分发，不允许分发修改后的版本。现有 GPAC 文件保持原样，未转码、未重封装、未裁剪。
- 原始 `URLS.txt` 与 `可他可能可测URLS.md` 保留为线索记录；其中“GPAC 计秒+蜂鸣”“2MB～30MB”“协议开源可入库”等描述不准确，以本说明和 [MANIFEST.csv](MANIFEST.csv) 为准。

## 目录与许可

| 目录/文件 | 数量 | 许可 | 内容 |
|---|---:|---|---|
| `mdn-cc0/` | 3 | CC0 1.0 | MDN 的 `flower` 短视频：VP8/Vorbis WebM、H.264/AAC MP4、分片 MP4 |
| `blender-open-movies/` | 4 | CC BY 3.0 | Blender 官方《Big Buck Bunny》与《Sintel》预告片，覆盖 MOV、Ogg、MP4、MKV |
| `mdn-open-movies/` | 2 | CC BY 3.0 | MDN 托管的《Sintel》与《Tears of Steel》短片片段，VP8/Vorbis WebM |
| `xiph-mango/` | 1 | CC BY 3.0 | Xiph 托管的《Tears of Steel》Opus 纯音频，用于 Opus pre-skip/长音频 |
| `synthetic-cc0/` | 18 | CC0 1.0 | 自产计数器＋蜂鸣声诊断样本，补齐 AV1、VP9/Opus、HEVC Main10、TS、AVI、60fps、1080p、4K、8K |
| `gpac-uhd-cc-by-nc-nd/` | 1 | CC BY-NC-ND 3.0 | 原目录已有的 GPAC HEVC Main + HE-AAC 测试原片 |
| `LICENSES/` | 3 | — | Creative Commons 官方许可全文：CC0 1.0、CC BY 3.0、CC BY-NC-ND 3.0 |
| [MANIFEST.csv](MANIFEST.csv) | — | — | 逐文件的字节数、时长、轨道、许可、上游 URL、修改状态与 SHA-256 |
| [SOURCES.md](SOURCES.md) | — | — | 上游直链、来源页、本地映射、网络候选与 HTTP Range 实测 |
| [UPSTREAM-URLS.txt](UPSTREAM-URLS.txt) | — | — | 23 条第三方媒体直链的纯 URL 列表，适合直接作为网络测试输入 |
| [NOTICE.md](NOTICE.md) | — | — | 署名、来源页与再分发注意事项 |

## 快速选型

| 验证目标 | 推荐文件 | 说明 |
|---|---|---|
| 最小 H.264/AAC MP4 | [flower.mp4](mdn-cc0/flower.mp4) | CC0，1.1 MB，960×540，29.97fps，5.055s |
| 分片 MP4 | [flower-fragmented.mp4](mdn-cc0/flower-fragmented.mp4) | CC0，H.264/AAC；视频轨起始 PTS 为 0.066733s，音频为 0，适合测试偏移处理 |
| 最小 VP8/Vorbis WebM | [flower.webm](mdn-cc0/flower.webm) | CC0，554 KB，960×540，29.97fps |
| Theora/Vorbis Ogg | [trailer_400p.ogg](blender-open-movies/trailer_400p.ogg) | 720×400，25fps，33s，约 4.2 MB |
| QuickTime MOV | [trailer_720x405.mov](blender-open-movies/trailer_720x405.mov) | H.264 Main + AAC-LC，720×405，25fps，约 7.4 MB |
| Matroska 封装 | [Sintel_Trailer.480p.DivX_Plus_HD.mkv](blender-open-movies/Sintel_Trailer.480p.DivX_Plus_HD.mkv) | 实际轨道是 H.264 High + AAC-LC，不是 DivX 视频；848×360，24fps |
| 真实画面 H.264/AAC | [sintel_trailer-480p.mp4](blender-open-movies/sintel_trailer-480p.mp4) | 854×480，24fps，52s，约 4.2 MB |
| 多声道 WebM | [sintel-short.webm](mdn-open-movies/sintel-short.webm) | VP8 + 6 声道 Vorbis，720×306，24fps，120s，约 5.0 MB |
| HEVC Main + HE-AAC | [hevcds_720p30_2M.mp4](gpac-uhd-cc-by-nc-nd/hevcds_720p30_2M.mp4) | 原片，1280×720，30fps，151.85s；**仅非商业、不得修改** |
| HEVC Main10 | [avsync_counter_12s_hevc_main10_aac.mp4](synthetic-cc0/avsync_counter_12s_hevc_main10_aac.mp4) | 640×360，30fps；另见 4K/8K 版本 |
| VP9 + Opus | [avsync_counter_12s_vp9_opus.webm](synthetic-cc0/avsync_counter_12s_vp9_opus.webm) | 640×360，30fps，12s，约 235 KB |
| AV1 + Opus | [avsync_counter_12s_av1_opus.webm](synthetic-cc0/avsync_counter_12s_av1_opus.webm) | AV1 Main，640×360，30fps，约 180 KB |
| 720p60 | [avsync_counter_12s_720p60_h264_aac.mp4](synthetic-cc0/avsync_counter_12s_720p60_h264_aac.mp4) | H.264 High + AAC-LC，1280×720，60fps，约 288 KB |
| 1080p30 | [avsync_counter_12s_1080p30_h264_aac.mp4](synthetic-cc0/avsync_counter_12s_1080p30_h264_aac.mp4) | H.264 High + AAC-LC，1920×1080，30fps，12s，约 257 KB |
| 1080p60 | [avsync_counter_12s_1080p60_h264_aac.mp4](synthetic-cc0/avsync_counter_12s_1080p60_h264_aac.mp4) | H.264 High + AAC-LC，1920×1080，60fps，12s，约 397 KB |
| 2160p60 / Main10 | [avsync_counter_12s_2160p60_hevc_main10_aac.mp4](synthetic-cc0/avsync_counter_12s_2160p60_hevc_main10_aac.mp4) | HEVC Main 10，3840×2160，60fps，约 0.96 MiB |
| 4K30 H.264/AAC | [avsync_counter_4s_2160p30_h264_aac.mp4](synthetic-cc0/avsync_counter_4s_2160p30_h264_aac.mp4) | H.264 High + AAC-LC，3840×2160，30fps，4s，约 174 KB |
| 4K30 VP9/Opus | [avsync_counter_4s_2160p30_vp9_opus.webm](synthetic-cc0/avsync_counter_4s_2160p30_vp9_opus.webm) | VP9 Profile 0 + Opus，3840×2160，30fps，4s，约 201 KB |
| 4K30 AV1/Opus | [avsync_counter_4s_2160p30_av1_opus.webm](synthetic-cc0/avsync_counter_4s_2160p30_av1_opus.webm) | AV1 Main + Opus，3840×2160，30fps，4s，约 119 KB |
| 8K30 HEVC Main10 | [avsync_counter_4s_4320p30_hevc_main10_aac.mp4](synthetic-cc0/avsync_counter_4s_4320p30_hevc_main10_aac.mp4) | HEVC Main 10，7680×4320，30fps，4s，约 345 KB |
| 8K60 HEVC Main10 | [avsync_counter_4s_4320p60_hevc_main10_aac.mp4](synthetic-cc0/avsync_counter_4s_4320p60_hevc_main10_aac.mp4) | HEVC Main 10，7680×4320，60fps，4s，约 1.15 MiB |
| 8K30 AV1/Opus | [avsync_counter_4s_4320p30_av1_opus.webm](synthetic-cc0/avsync_counter_4s_4320p30_av1_opus.webm) | AV1 Main + Opus，7680×4320，30fps，4s，约 227 KB |
| MPEG-TS | [avsync_counter_12s_h264_aac.ts](synthetic-cc0/avsync_counter_12s_h264_aac.ts) | H.264/AAC，640×360，30fps，约 237 KB |
| AVI（PCM，干净对齐） | [avsync_counter_12s_mpeg4_pcm.avi](synthetic-cc0/avsync_counter_12s_mpeg4_pcm.avi) | MPEG-4 Part 2 Simple Profile + PCM S16LE，640×360，30fps，约 2.9 MiB |
| AVI（MP3，延迟案例） | [avsync_counter_12s_mpeg4_mp3.avi](synthetic-cc0/avsync_counter_12s_mpeg4_mp3.avi) | MPEG-4 Part 2 + MP3；解码后蜂鸣声约晚 25ms，适合兼容性/延迟测试，不作零偏移基准 |
| Opus pre-skip / 长音频 | [tearsofsteel-stereo.opus](xiph-mango/tearsofsteel-stereo.opus) | 纯音频 Ogg Opus，48kHz 双声道，734.006s，约 8.35 MiB |
| 音画同步 / Seek | `synthetic-cc0/` 的 12s / 4s 系列 | 见下一节；覆盖 30fps、60fps、多容器、多编码，最高 8K60 |

## 自产 CC0 音画同步样本

`synthetic-cc0/` 中的文件由 FFmpeg 8.1.2 从程序化色块和正弦波直接生成，不含任何第三方画面或音频。它们是本目录原创的 CC0 1.0 素材，可用于替代缺失的“计数器＋蜂鸣声”测试集。

统一设计：

- 12s 系列含 640×360、720p60、1080p30/60、2160p60；4s 系列专用于 4K30 多编码与 8K30/60。画面中央大号整数每秒递增，底部同时显示帧序号 `frame n` 与媒体时间 `t=HH:MM:SS.mmm`。
- 每秒前 100ms 顶部横条变为黄色；每秒前 80ms 输出 1kHz 正弦蜂鸣，48kHz 双声道。
- 30fps 时整秒对应 `n=30, 60, ...`；60fps 时对应 `n=60, 120, ...`。
- 画面与声音均由时间零起算；容器/PTS 的起始偏移见下文。

| 文件（均在 `synthetic-cc0/`） | 视频轨道 | 音频轨道 | 字节数 |
|---|---|---|---:|
| `avsync_counter_12s_h264_aac.mp4` | H.264 High，640×360，30fps | AAC-LC 48kHz 2ch | 136,338 |
| `avsync_counter_12s_h264_aac.mkv` | H.264 High，640×360，30fps | AAC-LC 48kHz 2ch | 129,229 |
| `avsync_counter_12s_h264_aac.ts` | H.264 High，640×360，30fps | AAC-LC 48kHz 2ch | 243,084 |
| `avsync_counter_12s_hevc_main10_aac.mp4` | HEVC Main 10，10-bit，640×360，30fps | AAC-LC 48kHz 2ch | 154,000 |
| `avsync_counter_12s_vp9_opus.webm` | VP9 Profile 0，640×360，30fps | Opus 48kHz 2ch | 240,888 |
| `avsync_counter_12s_av1_opus.webm` | AV1 Main，640×360，30fps | Opus 48kHz 2ch | 183,820 |
| `avsync_counter_12s_720p60_h264_aac.mp4` | H.264 High，1280×720，60fps | AAC-LC 48kHz 2ch | 295,177 |
| `avsync_counter_12s_1080p30_h264_aac.mp4` | H.264 High，1920×1080，30fps | AAC-LC 48kHz 2ch | 257,048 |
| `avsync_counter_12s_1080p60_h264_aac.mp4` | H.264 High，1920×1080，60fps | AAC-LC 48kHz 2ch | 396,645 |
| `avsync_counter_12s_2160p60_hevc_main10_aac.mp4` | HEVC Main 10，10-bit，3840×2160，60fps | AAC-LC 48kHz 2ch | 1,007,024 |
| `avsync_counter_4s_2160p30_h264_aac.mp4` | H.264 High，3840×2160，30fps | AAC-LC 48kHz 2ch | 174,240 |
| `avsync_counter_4s_2160p30_vp9_opus.webm` | VP9 Profile 0，3840×2160，30fps | Opus 48kHz 2ch | 201,202 |
| `avsync_counter_4s_2160p30_av1_opus.webm` | AV1 Main，3840×2160，30fps | Opus 48kHz 2ch | 119,386 |
| `avsync_counter_4s_4320p30_hevc_main10_aac.mp4` | HEVC Main 10，10-bit，7680×4320，30fps | AAC-LC 48kHz 2ch | 345,465 |
| `avsync_counter_4s_4320p60_hevc_main10_aac.mp4` | HEVC Main 10，10-bit，7680×4320，60fps | AAC-LC 48kHz 2ch | 1,201,366 |
| `avsync_counter_4s_4320p30_av1_opus.webm` | AV1 Main，7680×4320，30fps | Opus 48kHz 2ch | 227,142 |
| `avsync_counter_12s_mpeg4_pcm.avi` | MPEG-4 Part 2 Simple Profile，640×360，30fps | PCM S16LE 48kHz 2ch | 3,081,508 |
| `avsync_counter_12s_mpeg4_mp3.avi` | MPEG-4 Part 2 Simple Profile，640×360，30fps | MP3 44.1kHz 2ch | 967,796 |

8K 只提供 HEVC Main10 与 AV1：它们才是实际用于 8K 解码的路径；没有为 8K 额外制造少见的 H.264 组合。4K 则同时覆盖 H.264、VP9、AV1 与 HEVC Main10，其中 HEVC Main10 的 4K60 版本为 12s。

时间线注意事项：

- 12s/4s 系列中的 MP4、直接编码的 MKV、WebM 与 PCM AVI：FFmpeg 解码后的首秒蜂鸣在 0.08s 结束，后续蜂鸣起点为 1.000021s、2.000021s……与整秒计数器一致到检测精度。
- MPEG-TS 保留原始 PTS：视频从 1.466667s 起，音频从 1.445333s 起；AAC 的约 21.3ms priming 与画面起始对齐，不应把裸 PTS 起点不同误判为音画错位。
- MP3 AVI：MP3 编解码 priming 使 FFmpeg 解码后的蜂鸣比计数器晚约 25ms；需要零偏移基准时请用同目录的 PCM AVI。
- MDN 的 `flower-fragmented.mp4` 自身带有起始 PTS 偏移，不属于自产样本，也不是零偏移基准。

## 上游源地址与网络测试

- [SOURCES.md](SOURCES.md) 集中记录全部 23 条第三方媒体直链、来源页、许可、本地映射和 12 条未下载的 GPAC 大文件网络候选。
- [UPSTREAM-URLS.txt](UPSTREAM-URLS.txt) 是纯 URL 列表，每行一条 HTTPS 直链，适合直接交给网络测试脚本或 `curl` 使用。
- 2026-12-20 实测 23/23 条直链对 `Range: bytes=100-199` 均返回 `206 Partial Content` 与正确的 `Content-Range`；四类主机普通 GET 均返回 `Accept-Ranges: bytes`。
- 18 个自产 `synthetic-cc0/` 文件没有第三方上游地址；推送到远程后使用托管 URL，或通过显式允许私有地址的本地静态服务测试。

## GPAC 提供的 13 条 URL 审计

上游源页：<https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/>。页面明确写明数据集按 [Creative Commons BY-NC-ND 3.0](https://creativecommons.org/licenses/by-nc-nd/3.0/) 分发；GPAC 官方发布说明也写明 `CC BY-NC-ND`。它允许非商业原样分发，但不是可自由修改的开源素材许可。

现有文件实测为 HEVC Main、1280×720、30fps、8-bit，HE-AAC 48kHz 双声道，151.851s；是 4Ever 项目拍摄并剪辑的专业序列，不是计数器/蜂鸣测试片。

| `URLS.txt` 中的文件名 | 上游 Content-Length（字节） | 本地状态 |
|---|---:|---|
| `hevcds_720p30_2M.mp4` | 34,412,388 | 已保留并校验，CC BY-NC-ND 3.0 原片 |
| `hevcds_720p30_3M.mp4` | 51,555,743 | 未拉取：超过 10 MB 偏好 |
| `hevcds_720p60_3M.mp4` | 51,447,382 | 未拉取：超过 10 MB 偏好 |
| `hevcds_720p60_4M.mp4` | 68,439,131 | 未拉取：超过 10 MB 偏好 |
| `hevcds_1080p30_4M.mp4` | 66,161,278 | 未拉取：超过 10 MB 偏好 |
| `hevcds_1080p30_6M.mp4` | 100,462,173 | 未拉取：超过 10 MB 偏好 |
| `hevcds_1080p60_6M.mp4` | 99,933,346 | 未拉取：超过 10 MB 偏好 |
| `hevcds_1080p60_8M.mp4` | 134,968,209 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |
| `hevcds_1080p60_Main10_8M.mp4` | 130,980,769 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |
| `hevcds_2160p60_12M.mp4` | 190,927,829 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |
| `hevcds_2160p60_15M.mp4` | 243,218,977 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |
| `hevcds_2160p60_20M.mp4` | 329,004,717 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |
| `hevcds_2160p60_Main10_20M.mp4` | 323,898,649 | 未拉取：超过 10 MB 偏好，且超过 100 MiB |

13 条中没有 ≤10 MB 的文件。其余 12 条全部大于 51 MB，并且受 ND 约束不能压小、裁剪或转码后冒充原素材，因此没有拉入本地；需要时可凭 `URLS.txt` 原样补取。上表也解释了为何不为 2160p60/Main10 再复制一份数百 MB 的 GPAC 文件：自产 CC0 样本已经用远低于 10 MB 的单文件覆盖了 1080p、2160p60 与 4320p30/60 解码路径。

原始线索中的 FFmpeg FATE、Xiph `derf`、GStreamer 等目录没有可直接照搬的统一授权结论：FATE/samples 根目录没有覆盖全部文件的统一许可，Xiph `derf` 明确要求逐文件查看随附的 copyright/readme，原始笔记也没有给出确定的文件 URL。因此本轮没有从这些目录猜取文件，而是采用授权可直接核验的 Blender 官方文件、MDN `shared-assets`、Xiph Mango 与 GPAC 原文件。

## 校验与维护

校验日期：2026-12-20；工具：FFmpeg/FFprobe 8.1.2。

- 29/29 个媒体文件通过全流解码：`ffmpeg -v error -xerror -i <file> -map 0:v? -map 0:a? -f null NUL`，无解码错误。4s 系列实际解码帧数为 30fps 的 120 帧、60fps 的 240 帧；1080p30/60 的 12s 系列为 360/720 帧，均与容器声明一致。
- 每个文件的 SHA-256、时长、轨道、分辨率和帧率见 [MANIFEST.csv](MANIFEST.csv)。
- 自产样本用 `silencedetect=noise=-35dB:d=0.02` 核对蜂鸣时间；已目检 1080p、4K 的 H.264/VP9/AV1 与 8K 的 HEVC/AV1 代表帧，确认计数器、帧号和时间戳可读，1080p30 的整秒帧号为 30、1080p60 为 60，8K30 为 30、8K60 为 60。
- 校验范围是素材完整性与 FFmpeg 解码；尚未接入 LingFan.Media 播放器做回归测试。
- 若根 `.gitignore` 仍忽略 `/Resources`，这些文件默认不会进入 Git；推送到远程前需由维护者决定跟踪方式。当前媒体文件均小于 100 MiB，但 34.4 MB 的 GPAC 文件超过本目录的 10 MB 偏好。
- 不要改写 `gpac-uhd-cc-by-nc-nd/` 下的文件字节。替换其他素材时，同步更新 [MANIFEST.csv](MANIFEST.csv) 与 [NOTICE.md](NOTICE.md)。
