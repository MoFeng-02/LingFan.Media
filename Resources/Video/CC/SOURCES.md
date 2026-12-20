# 上游源地址与网络测试记录

本文件集中记录 `Resources/Video/CC` 中第三方素材的源地址，供后续直链播放、HTTP Range 定位、断点续传和远程拉取测试使用。

- 逐文件的机器可读映射与 SHA-256：[MANIFEST.csv](MANIFEST.csv) 的 `upstream_url` 列。
- 纯 URL 列表：[UPSTREAM-URLS.txt](UPSTREAM-URLS.txt)，共 23 行，每行一条可直接下载媒体字节的 HTTPS 地址，不含 HTML 页面或注释。
- 原始的 13 条 GPAC 线索仍在 `URLS.txt`；`UPSTREAM-URLS.txt` 是它的超集，另含 10 条已收录的 MDN、Blender、Xiph 直链。

## 网络实测摘要

实测日期：2026-12-20。

- **23/23 条直链支持非零起点 Range。** 使用 `curl -L -r 100-199` 请求字节区间，全部返回 `206 Partial Content`、`Content-Range: bytes 100-199/<total>`，响应正文均为 100 字节，`total` 与清单字节数及本地文件大小一致。
- **四类主机均宣告 `Accept-Ranges: bytes`。** 对 `download.blender.org`、`download.tsi.telecom-paristech.fr`、`mdn.github.io`、`media.xiph.org` 各取一条执行普通 GET，均返回 `Accept-Ranges: bytes`；与 206 实测一起，满足 `NetworkMediaSource` 的基于 Range 重开连接的定位条件。
- 这些是第三方公共源，可用性、CDN 节点、限速与响应头可能变化；本记录只代表上述日期的实测结果，不代表上游提供 SLA。
- 18 个自产 CC0 文件没有第三方上游地址，不在 23 条列表中；它们适合在推送到远程后使用托管地址测试，或通过显式允许私有地址的本地静态服务器测试。

## 已下载到本地的第三方直链（11 条）

| 本地文件 | 上游直链 | 字节数 | 许可 |
|---|---|---:|---|
| [blender-open-movies/Sintel_Trailer.480p.DivX_Plus_HD.mkv](blender-open-movies/Sintel_Trailer.480p.DivX_Plus_HD.mkv) | <https://download.blender.org/durian/trailer/Sintel_Trailer.480p.DivX_Plus_HD.mkv> | 7,420,639 | CC-BY-3.0 |
| [blender-open-movies/sintel_trailer-480p.mp4](blender-open-movies/sintel_trailer-480p.mp4) | <https://download.blender.org/durian/trailer/sintel_trailer-480p.mp4> | 4,372,373 | CC-BY-3.0 |
| [blender-open-movies/trailer_400p.ogg](blender-open-movies/trailer_400p.ogg) | <https://download.blender.org/peach/trailer/trailer_400p.ogg> | 4,360,399 | CC-BY-3.0 |
| [blender-open-movies/trailer_720x405.mov](blender-open-movies/trailer_720x405.mov) | <https://download.blender.org/peach/trailer/trailer_720x405.mov> | 7,750,868 | CC-BY-3.0 |
| [gpac-uhd-cc-by-nc-nd/hevcds_720p30_2M.mp4](gpac-uhd-cc-by-nc-nd/hevcds_720p30_2M.mp4) | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_720p30_2M.mp4> | 34,412,388 | CC-BY-NC-ND-3.0 |
| [mdn-cc0/flower-fragmented.mp4](mdn-cc0/flower-fragmented.mp4) | <https://mdn.github.io/shared-assets/videos/flower-fragmented.mp4> | 1,128,668 | CC0-1.0 |
| [mdn-cc0/flower.mp4](mdn-cc0/flower.mp4) | <https://mdn.github.io/shared-assets/videos/flower.mp4> | 1,128,375 | CC0-1.0 |
| [mdn-cc0/flower.webm](mdn-cc0/flower.webm) | <https://mdn.github.io/shared-assets/videos/flower.webm> | 554,058 | CC0-1.0 |
| [mdn-open-movies/sintel-short.webm](mdn-open-movies/sintel-short.webm) | <https://mdn.github.io/shared-assets/videos/sintel-short.webm> | 5,282,875 | CC-BY-3.0 |
| [mdn-open-movies/tears-of-steel-battle-clip-medium.webm](mdn-open-movies/tears-of-steel-battle-clip-medium.webm) | <https://mdn.github.io/shared-assets/videos/tears-of-steel-battle-clip-medium.webm> | 3,451,423 | CC-BY-3.0 |
| [xiph-mango/tearsofsteel-stereo.opus](xiph-mango/tearsofsteel-stereo.opus) | <https://media.xiph.org/mango/tearsofsteel-stereo.opus> | 8,757,385 | CC-BY-3.0 |

## 仅作为网络候选的 GPAC 直链（12 条，未下载）

这 12 条均为 `CC-BY-NC-ND-3.0`，因为超过单文件 10 MB 的体积偏好而未存入本地；它们仍可用于大文件网络读取、Range 定位和限速测试。不得裁剪、转码或重封装后分发。

| 上游文件名 | 上游直链 | 字节数 |
|---|---|---:|
| `hevcds_720p30_3M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_720p30_3M.mp4> | 51,555,743 |
| `hevcds_720p60_3M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_720p60_3M.mp4> | 51,447,382 |
| `hevcds_720p60_4M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_720p60_4M.mp4> | 68,439,131 |
| `hevcds_1080p30_4M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_1080p30_4M.mp4> | 66,161,278 |
| `hevcds_1080p30_6M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_1080p30_6M.mp4> | 100,462,173 |
| `hevcds_1080p60_6M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_1080p60_6M.mp4> | 99,933,346 |
| `hevcds_1080p60_8M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_1080p60_8M.mp4> | 134,968,209 |
| `hevcds_1080p60_Main10_8M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_1080p60_Main10_8M.mp4> | 130,980,769 |
| `hevcds_2160p60_12M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_2160p60_12M.mp4> | 190,927,829 |
| `hevcds_2160p60_15M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_2160p60_15M.mp4> | 243,218,977 |
| `hevcds_2160p60_20M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_2160p60_20M.mp4> | 329,004,717 |
| `hevcds_2160p60_Main10_20M.mp4` | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/mux_sources/hevcds_2160p60_Main10_20M.mp4> | 323,898,649 |

## 来源页与许可索引

| 来源 | 页面 | 许可 |
|---|---|---|
| GPAC / 4Ever UHD HEVC DASH 数据集 | <https://download.tsi.telecom-paristech.fr/gpac/dataset/dash/uhd/> | CC BY-NC-ND 3.0 |
| GPAC 发布说明 | <https://www.gpac.io/tag/uhd/> | 说明数据集按 CC BY-NC-ND 发布 |
| Big Buck Bunny | <https://peach.blender.org/about/> | CC BY 3.0 |
| Sintel | <https://www.sintel.org/about/> | CC BY 3.0 |
| Tears of Steel | <https://mango.blender.org/about/> | CC BY 3.0 |
| Xiph Mango 镜像说明 | <https://media.xiph.org/mango/README.txt> | CC BY 3.0 |
| MDN shared-assets 仓库与许可说明 | <https://github.com/mdn/shared-assets> · <https://github.com/mdn/shared-assets/blob/main/README.md> | 素材为 CC0 或宽松许可；电影片段沿用原作 CC BY 3.0 |

本地许可全文在 `LICENSES/`，逐来源署名与再分发限制见 [NOTICE.md](NOTICE.md)。

## 维护约定

- 新增第三方素材时，同时写入 `MANIFEST.csv` 的 `upstream_url`、本文件对应分组和 `UPSTREAM-URLS.txt`。
- 自产 `synthetic-cc0/` 文件的 `upstream_url` 留空，不伪造上游地址。
- 复测网络时，以 `UPSTREAM-URLS.txt` 为输入；若某条直链失效，记录日期与响应，不要把失效链接替换成来源页。
