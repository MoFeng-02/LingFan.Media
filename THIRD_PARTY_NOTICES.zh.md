# 第三方组件与许可证声明（Third-Party Notices）

> English version: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

本仓库 **LingFan.Media** 以 Apache-2.0 许可证分发，是 .NET 平台的跨平台媒体基础设施。
本项目对 FFmpeg / LibVLC 的原生共享库**仅以运行时动态链接方式使用**，不修改、不合并其
源码或静态库；托管绑定层为本项目自有 Apache-2.0 代码。本文件为随产品分发的合规声明，
各节义务与事实均可对照仓库源码及 NuGet 包内容核查。

平台验证现状与后端矩阵见 [README](README.zh.md)；本文件仅记录授权与合规事实。

---

## 1. FFmpeg（LGPL 2.1+，原生共享库）

- **用途**：解封装（`libavformat`）、解码（`libavcodec`）、缩放/像素转换（`libswscale`）、
  重采样（`libswresample`）、工具（`libavutil`）。
- **构建口径**：本库按 **LGPL 共享构建**设计（推荐 BtbN FFmpeg Builds 的 `lgpl-shared` 变体，
  <https://github.com/BtbN/FFmpeg-Builds/releases>）。加载期检查授权：`--enable-nonfree`
  构建不可再分发，直接拒绝；检测到 GPL（`--enable-gpl`）构建会警告但不阻断，是否接受由此
  产生的 GPL 义务由宿主自行决定。gyan.dev 的 `full_build-shared` / `essentials_build` 为 GPL
  且含静态成分（静态成分另会破坏 LGPL 可替换性），不推荐。
- **加载方式**：自写绑定（`[LibraryImport]` + `NativeLibrary`）在运行时动态加载共享库；
  路径经 `FFmpegOptions.FFmpegLibraryPath` 配置（默认应用程序基目录），共享库可由用户
  独立替换/升级，无需重编译本项目。
- **版本覆盖（ABI）**：FFmpeg 8.x-9.0（avutil 主版本 60/61）；加载后以 `avutil_version()`
  校验。同一部署内各组件主版本须一致。更早版本在加载期即被拒绝，因为结构体镜像按
  60/61 的布局校准。
- **分发形态**：共享库不随本仓库源码或 NuGet 包分发，由宿主应用部署时自行放置；
  本地开发目录副本已被 `.gitignore` 忽略。
- **源码与许可证文本**：<https://ffmpeg.org/legal.html>。

## 2. LibVLC / VLC（LGPL 2.1+，原生共享库）

- **用途**：可选播放后端（解封装/解码/输出），经自有绑定 `VLCNative` 在运行时动态加载
  `libvlc` / `libvlccore` 共享库。
- **许可证**：libVLC 引擎与绝大多数播放相关模块为 LGPL 2.1+（VideoLAN 官方重新授权公告：
  <https://www.videolan.org/press/lgpl-libvlc.html>、
  <https://www.videolan.org/press/lgpl-modules.html>）。
- **GPL 模块边界**：VLC 中少数非播放模块（流媒体/转码、界面、libdvdcss）仍为 GPLv2；
  本项目仅将 libVLC 用于本地播放，不加载、不再分发这些模块。
- **分发形态**：共享库不随本仓库源码或 NuGet 包分发。测试程序经 `VideoLAN.LibVLC.Windows`
  NuGet 包获取原生库（该类测试工程均 `IsPackable=false`，不参与发布）；生产部署由宿主
  应用自行放置，可独立替换/升级。
- **源码与许可证文本**：<https://www.videolan.org/legal.html>、
  <https://code.videolan.org/videolan/vlc>。

## 3. 托管绑定层与本项目授权

- **托管绑定层均为本项目自有代码（Apache-2.0）**：FFmpeg 绑定与 `VLCNative` 均为自写
  P/Invoke（`[LibraryImport]` 源生成），无任何第三方托管绑定依赖（不使用
  `FFmpeg.AutoGen`、`LibVLCSharp` 等），未做 ILMerge / ILRepack。
- **NuGet 分发物**：本项目自有 IL 程序集与宽松许可证（MIT/Apache-2.0）纯托管依赖；
  不含任何第三方原生二进制或 LGPL 托管程序集。
- **动态链接与授权独立性**：本项目经运行时动态链接调用 FFmpeg / LibVLC，未将其实现代码
  并入自有托管程序集。该分发形态旨在满足 LGPL 2.1 第 6 条的组合分发条件，并保持本项目
  自有代码以 Apache-2.0 授权。因分发或组合 LGPL 库而产生的义务，须按适用的 LGPL 版本与
  实际分发安排评估；此类义务（许可证文本、源码获取途径、可替换/重链能力）附着于被分发
  的原生二进制，由该二进制的分发者承担。
- **持续合规前提**：
  1. 保持动态链接，不静态合并原生库；
  2. 本库按 LGPL 口径设计：检测到 GPL FFmpeg 构建会警告，是否接受 GPL 义务由宿主自行决定；VLC 仅加载 LGPL 引擎模块，不加载 GPL 专属模块；
  3. 随产品附带本声明文件，并提供 FFmpeg / LibVLC 源码获取途径；
  4. 保证共享库可替换。移动端（iOS/Android）受商店沙箱限制时，按 LGPL 第 6 条随产品
     提供对应库源码与可重链的目标文件，使接受者具备重链能力。

## 4. NativeAOT 发布

NativeAOT 将本项目的托管程序集（含自有的原生 API 绑定层）编译进应用可执行文件。
FFmpeg / libvlc 原生共享库仍独立部署、运行时加载；NativeAOT 不会将这些原生库静态
并入可执行文件。

- 被编入的托管绑定层为本项目自有 Apache-2.0 代码，不产生 copyleft 分发义务；
- 下游发布时仍须按第 3 节随产品提供原生库的许可证文本与源码获取途径；原生库在任何
  发布模式下均可独立替换；
- 随下游应用分发的任何第三方原生库，其授权义务须按各自适用的许可证与分发条件独立评估。

若未来引入第三方 LGPL 托管绑定（非自有代码），须重新评估其 AOT 分发义务。

## 5. 宽松许可证依赖

- **Silk.NET.Vulkan / Silk.NET.Core 2.23.0（MIT）**：仅复用 Vulkan API 纯数据类型定义
  （struct/enum/handle）；函数绑定与加载为本项目自写零反射层（`VulkanNative`），不使用
  Silk.NET 运行时绑定。随产品保留其版权与许可声明即可。
- **Vortice.Direct3D11 / Vortice.DXGI / Vortice.D3DCompiler（MIT）**：D3D11/DXGI 互操作
  托管绑定。
- **Microsoft.Extensions.\*（MIT）**：DI/日志/选项抽象。
- 其余 UI/工具工程依赖（Avalonia 等，MIT）不参与核心库 NuGet 分发面。

义务：以上均为宽松许可证，无 copyleft；随产品分发时保留版权与许可声明。

## 6. 参考材料（仅本地，不分发）

FFmpeg 源码/文档仅作行为对账与公开 API 用法参考，存在于本地开发目录（`.gitignore`
忽略），不入库、不随包分发。本项目未复制、翻译或改写 FFmpeg 的任何源码。

## 7. 编解码实现与专利授权边界

### 7.1 自有代码范围

本项目自有代码**不含任何编解码算法实现**。其媒体管线代码分为下表四类；其余自有代码（音频 DSP 效果、UI 控件、网络/SSRF 防护）同样不含编解码实现：

| 类别 | 内容 | 边界 |
| --- | --- | --- |
| 函数绑定 | P/Invoke / `[LibraryImport]` 声明与加载器 | 仅声明第三方公开 API 签名，不含被调用方实现 |
| 管线编排 | 后端选择与回退、会话生命周期、DI 装配 | 纯调度逻辑 |
| 帧调度 | 帧池、时钟同步、Seek、零拷贝互操作与上屏 | 搬运/同步已解码像素，不产生像素 |
| 容器解析 | MP4 等封装结构解析（`Formats.MP4`） | 读取封装结构，压缩 packet 原样转交解码器；不解析、不解码压缩码流（无熵解码、变换、运动补偿、参考帧重建） |

全部压缩/解压运算由非本项目的执行体完成：操作系统内置组件（Media Foundation、
MediaCodec、AVFoundation）、GPU 驱动，或集成方自行部署的第三方共享库（FFmpeg、libvlc）。

### 7.2 专利授权

本项目 Apache-2.0 许可证仅覆盖自有代码的版权与本项目贡献者自身的专利权利要求，
**不授予、也不暗示授予**任何第三方编解码标准专利（包括但不限于 H.264/AVC、H.265/HEVC、
AAC，以及声称免版税的格式如 AV1）的许可；免版税许可的适用范围以各自许可文本为准。
此类专利由各自权利人/专利池（如 Via Licensing Alliance、Access Advance）独立管理。

集成方/分发方的义务取决于实际分发与使用形态，事实归类如下（非法律结论）：

| 情形 | 事实归类 |
| --- | --- |
| 仅调用操作系统组件或 GPU 驱动解码 | 编解码实现由操作系统或硬件平台提供，本项目不分发该实现。适用专利许可是否覆盖集成方/分发方的活动，取决于相关平台条款、专利权、司法辖区与使用形态；本集成方式不隐含任何下游专利授权 |
| 自行部署 FFmpeg/libvlc 等共享库并随产品分发 | 该分发行为涉及含编解码器实现的二进制，LGPL 义务（第 1–3 节）与标准专利许可评估均落在分发者 |
| 最终用户个人消费性使用 | 部分专利池条款对消费者个人非商业使用另有覆盖，以各池当期许可文本为准 |

是否需要及取得何种专利许可，取决于启用的格式、分发形态、数量与司法辖区（专利具有
地域性，各标准专利有效期不同）。**评估并取得所需许可是集成方/分发方自身的责任**，
请向相关专利池、专利权人或法律顾问核实当期条款。

### 7.3 后端边界

每个后端均为可选注册的非核心组件，可整体移除而不影响核心契约与其余后端；后端代码
仅调用操作系统、GPU 驱动或第三方库公开文档化的 API，不反向工程、不修改、不合并其
内部实现。

---

> 本文件为工程层面的事实披露与合规说明，不构成法律意见。涉及商业分发时，建议由
> 法务或专业律师结合具体产品形态与目标市场作最终判断。