# 来源、署名与许可

本目录的媒体文件是独立作品，按文件分别适用下表许可，不统一适用 LingFan.Media 项目代码的 Apache-2.0。逐文件的精确 URL、字节数、修改状态与 SHA-256 见 [MANIFEST.csv](MANIFEST.csv)；许可全文见 `LICENSES/`。

## CC0 1.0

许可全文：[CC0-1.0.txt](LICENSES/CC0-1.0.txt)；许可说明：<https://creativecommons.org/publicdomain/zero/1.0/>。

- `mdn-cc0/flower.webm`、`mdn-cc0/flower.mp4`、`mdn-cc0/flower-fragmented.mp4`  
  来源：MDN Web Docs `shared-assets`，<https://github.com/mdn/shared-assets>。仓库说明共享素材为 CC0 或宽松许可；这组三个文件位于视频素材目录，上游旧示例路径为 `cc0-videos`。本目录未修改文件。
- `synthetic-cc0/` 下全部 18 个文件（含 1080p、4K、8K 小样本）  
  来源：LingFan.Media 使用 FFmpeg 8.1.2 从程序化色块与正弦波生成，无第三方画面或音频。作者以 CC0 1.0 贡献这些文件。

## CC BY 3.0

许可全文：[CC-BY-3.0.txt](LICENSES/CC-BY-3.0.txt)；许可说明：<https://creativecommons.org/licenses/by/3.0/>。

### Big Buck Bunny

署名：**Big Buck Bunny © 2008 Blender Foundation | peach.blender.org**。  
官方许可页：<https://peach.blender.org/about/>；源文件目录：<https://download.blender.org/peach/trailer/>。

- `blender-open-movies/trailer_720x405.mov`
- `blender-open-movies/trailer_400p.ogg`

两个文件为官方预告片原件，本目录未修改。

### Sintel

署名：**Sintel © Blender Foundation | durian.blender.org**。  
官方许可页：<https://www.sintel.org/about/>；源文件目录：<https://download.blender.org/durian/trailer/>。

- `blender-open-movies/sintel_trailer-480p.mp4`
- `blender-open-movies/Sintel_Trailer.480p.DivX_Plus_HD.mkv`  
  两个文件为官方预告片原件，本目录未修改。文件名中的 `DivX_Plus_HD` 是发行档位名称，实际轨道为 H.264 High 与 AAC-LC。
- `mdn-open-movies/sintel-short.webm`  
  来源：MDN Web Docs `shared-assets`，<https://mdn.github.io/shared-assets/videos/sintel-short.webm>。这是上游提供的《Sintel》短片剪辑；本目录未再修改。

### Tears of Steel

署名：**(CC) Blender Foundation | mango.blender.org**。  
官方许可页：<https://mango.blender.org/about/>；Xiph 镜像说明：<https://media.xiph.org/mango/README.txt>。

- `mdn-open-movies/tears-of-steel-battle-clip-medium.webm`  
  来源：MDN Web Docs `shared-assets`，<https://mdn.github.io/shared-assets/videos/tears-of-steel-battle-clip-medium.webm>。这是上游提供的战斗片段剪辑；本目录未再修改。
- `xiph-mango/tearsofsteel-stereo.opus`  
  来源：Xiph.Org Mango 镜像，<https://media.xiph.org/mango/tearsofsteel-stereo.opus>。纯音频，本目录未修改。

## CC BY-NC-ND 3.0

许可全文：[CC-BY-NC-ND-3.0.txt](LICENSES/CC-BY-NC-ND-3.0.txt)；许可说明：<https://creativecommons.org/licenses/by-nc-nd/3.0/>。

- `gpac-uhd-cc-by-nc-nd/hevcds_720p30_2M.mp4`  
  来源：GPAC / 4Ever project，*Ultra High Definition HEVC DASH Data Set*。  
  源页：<https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/>。  
  源页明确写明数据集内容按 CC BY-NC-ND 3.0 分发；GPAC 发布说明：<https://www.gpac.io/tag/uhd/>。

再分发限制：

- 仅限非商业目的；本项目仅将其用于开源/非商业测试。
- 可以原样复制、分发和传输；必须保留署名与许可信息，不得附加额外法律或技术限制。
- **不得分发修改后的素材**，包括裁剪、转码、重封装、加字幕或改画面。保持此文件字节不变；如需修改版，应联系 4Ever 合作方取得另行许可，或改用本目录的自产 CC0 样本。
- 该文件与项目 Apache-2.0 代码是聚合关系，不表示 GPAC 原片采用 Apache-2.0。

以上为上游许可信息与再分发注意事项的记录，不构成法律意见。
