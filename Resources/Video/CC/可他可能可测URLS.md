
1. GPAC 官方“计秒+蜂鸣”精准对齐测试集（最推荐，2MB～30MB）

画面每秒跳大号数字计数器 + 整秒清脆蜂鸣声，专测 AV Sync 与 Seek 对齐，协议开源可入库：
• MP4 / H.264 + AAC 计秒基准目录：访问 GPAC Media 测试归档 或主目录 GPAC Dataset 根目录，进入 dash 或 mp4 子目录，直接下载文件名带 counter（如 counter_30s、counter-10min）的 .mp4 文件。

2. FFmpeg 官方 FATE 回归测试样本库（覆盖 AVI / MKV / MOV / MPEG-TS）

单个文件普遍只有 几百 KB 到 15MB，包含烧录时间码（Timecode）、闪白块+脉冲音、B 帧重排和音画偏移样本：
• 时间码与同步样本目录：
	• 访问 FFmpeg Samples 仓库 - timecode 目录（下载带烧录时间码的 MOV / MXF / MP4 样本）。
	• 访问 FFmpeg Samples 仓库 - sync 同步目录 后直接点击 sync/、avsync/ 或按格式进入 Matroska/、MPEG-4/、V-codecs/ 挑选 10MB 以内的小文件。

3. Blender 开源电影官方轻量多格式包（覆盖 MP4 / WebM / Ogg，CC BY 3.0）

片头与打斗/动作瞬态音效非常清晰，且同一段片源官方直接压好了多种封装与编码，适合横比不同容器的同步表现：
• Big Buck Bunny 多格式下载页：访问 Big Buck Bunny 官方归档镜像，直接挑小于 100MB 的小体积档位下载：
	• MP4 (H.264 + AAC)：big_buck_bunny_480p_h264.mov（约 60MB）或 360p/480p .mp4
	• WebM / Ogg (VP8/Theora + Vorbis)：big_buck_bunny_480p_stereo.ogg（约 25MB）
• Tears of Steel 轻量测试片（含真人对话口型与科幻爆炸音效）：访问 Tears of Steel 官方下载镜像，选择 tears_of_steel_720p.mov 之外的小码率版本（或 480p 档位，控制在 100MB 以内）。

4. WebM / AV1 / Opus 现代开源编码官方测试样本（< 20MB）

补齐现代免版税编码（AV1、VP9、Opus）的音画同步与 Opus Pre-skip 延迟测试：
• Xiph.org 开源媒体测试库：访问 Xiph.org 测试媒体总目录，进入 video/derf/ 或 opus/、webm/ 子目录，下载带人声口型（如 akiyo、foreman、claire 等标准测试序列封装版）或短时长高清片段（普遍 5MB～40MB）。
• GStreamer 开源测试媒体库：访问 GStreamer 官方测试媒体目录，里面按格式分类存放了大量 1MB～30MB 的 .webm、.mkv、.mp4 音画同步测试片段，可直接右键另存为。
