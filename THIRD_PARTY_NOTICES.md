# Third-Party Notices

This repository, **LingFan.Media**, is distributed under the Apache License 2.0 and is a
cross-platform media infrastructure for .NET. The project uses the FFmpeg / LibVLC native
shared libraries **only via runtime dynamic linking**; their sources and static libraries
are never modified or merged into this project. All managed binding layers are the
project's own Apache-2.0 code. This file is the compliance notice shipped with products;
every statement below can be verified against the repository sources and NuGet package
contents.

Platform validation status and the backend matrix are documented in the
[README](README.md); this file records licensing and compliance facts only.

---

## 1. FFmpeg (LGPL 2.1+, native shared libraries)

- **Purpose**: demuxing (`libavformat`), decoding (`libavcodec`), scaling/pixel conversion
  (`libswscale`), resampling (`libswresample`), utilities (`libavutil`).
- **Build guidance**: the library is designed around **LGPL shared builds** (recommended:
  the `lgpl-shared` variants of BtbN FFmpeg Builds, <https://github.com/BtbN/FFmpeg-Builds/releases>).
  The license is checked at load time: a `--enable-nonfree` build is non-redistributable and
  rejected outright; a GPL (`--enable-gpl`) build triggers a warning but is not blocked —
  whether to accept the resulting GPL obligations is the host's own decision. gyan.dev
  `full_build-shared` / `essentials_build` are GPL and partly static (the static components
  also break LGPL replaceability), so they are not recommended.
- **Loading**: the project's own bindings (`[LibraryImport]` + `NativeLibrary`) load the
  shared libraries at runtime. The path is configurable via
  `FFmpegOptions.FFmpegLibraryPath` (default: application base directory); users can
  replace/upgrade the libraries independently without recompiling this project.
- **ABI coverage**: FFmpeg 8.x-9.0 (avutil major versions 60/61), verified via
  `avutil_version()` after loading. Component major versions must match within a
  deployment. Earlier releases are rejected at load time because the struct mirrors
  are calibrated to the 60/61 layout.
- **Distribution**: the shared libraries are not distributed with this repository's
  sources or NuGet packages; the host application places them at deployment time. Local
  development copies are `.gitignore`d.
- **Source & license text**: <https://ffmpeg.org/legal.html>.

## 2. LibVLC / VLC (LGPL 2.1+, native shared libraries)

- **Purpose**: optional playback backend (demuxing/decoding/output), dynamically loading
  `libvlc` / `libvlccore` at runtime through the project's own `VLCNative` bindings.
- **License**: the libVLC engine and the vast majority of playback-related modules are
  LGPL 2.1+ (VideoLAN relicensing announcements:
  <https://www.videolan.org/press/lgpl-libvlc.html>,
  <https://www.videolan.org/press/lgpl-modules.html>).
- **GPL module boundary**: a few non-playback VLC modules (streaming/transcoding, UI,
  libdvdcss) remain GPLv2. This project uses libVLC for local playback only and neither
  loads nor redistributes those modules.
- **Distribution**: the shared libraries are not distributed with this repository's
  sources or NuGet packages. Test programs obtain them via the `VideoLAN.LibVLC.Windows`
  NuGet package (all such test projects are `IsPackable=false` and never published);
  production deployments place them independently, replaceable/upgradable.
- **Source & license text**: <https://www.videolan.org/legal.html>,
  <https://code.videolan.org/videolan/vlc>.

## 3. Managed binding layers & project licensing

- **All managed binding layers are the project's own Apache-2.0 code**: the FFmpeg
  bindings and `VLCNative` are hand-written P/Invoke (`[LibraryImport]` source-generated),
  with no third-party managed binding dependencies (no `FFmpeg.AutoGen`, no
  `LibVLCSharp`), and no ILMerge / ILRepack.
- **NuGet artifacts**: the project's own IL assemblies plus permissively licensed
  (MIT/Apache-2.0) managed dependencies only; no third-party native binaries and no LGPL
  managed assemblies.
- **Dynamic linking and license independence**: the project invokes FFmpeg / LibVLC via
  runtime dynamic linking and does not incorporate their implementation code into its own
  managed assemblies. This distribution model is intended to satisfy the LGPL 2.1 §6
  conditions for combined distribution and to keep the project's own code under
  Apache-2.0. Obligations arising from distributing or combining LGPL libraries must be
  assessed under the applicable LGPL version and the actual distribution arrangement;
  such obligations (license text, source availability, replaceability/relinkability)
  attach to the distributed native binaries and are borne by their distributor.
- **Continuing compliance conditions**:
  1. Keep dynamic linking; never statically merge the native libraries.
  2. The library is designed around LGPL builds: a GPL FFmpeg build is detected and warned at load time, and whether to accept GPL obligations is the host's own decision; VLC loads only LGPL engine modules, never GPL-only modules.
  3. Ship this notice with products and provide FFmpeg / LibVLC source availability.
  4. Keep the shared libraries replaceable. On mobile platforms (iOS/Android) where
     store sandboxing prevents in-place replacement, provide the corresponding library
     sources and relinkable object files per LGPL §6 so recipients can relink.

## 4. NativeAOT publishing

NativeAOT compiles the project's managed assemblies — including its own native API
binding layers — into the application executable. The FFmpeg / libvlc native shared
libraries remain independently deployed and runtime-loaded; NativeAOT does not
statically incorporate these native libraries into the executable.

- The managed bindings compiled in are the project's own Apache-2.0 code, so this
  creates no copyleft distribution obligations.
- Downstream publications must still ship the native libraries' license texts and
  source availability per Section 3; the native libraries remain independently
  replaceable under every publishing mode.
- The licensing obligations of any third-party native libraries distributed with a
  downstream application must be assessed independently under their applicable licenses
  and distribution conditions.

If a third-party LGPL managed binding (not the project's own code) is ever introduced,
its AOT distribution obligations must be reassessed.

## 5. Permissively licensed dependencies

- **Silk.NET.Vulkan / Silk.NET.Core 2.23.0 (MIT)**: only the pure Vulkan API data-type
  definitions (struct/enum/handle) are reused; function binding and loading are the
  project's own reflection-free layer (`VulkanNative`), not Silk.NET's runtime bindings.
  Retain the copyright and license notice when distributing.
- **Vortice.Direct3D11 / Vortice.DXGI / Vortice.D3DCompiler (MIT)**: D3D11/DXGI interop
  managed bindings.
- **Microsoft.Extensions.\* (MIT)**: DI/logging/options abstractions.
- Other UI/tooling dependencies (Avalonia etc., MIT) are not part of the core libraries'
  NuGet distribution surface.

Obligation: all of the above are permissive licenses without copyleft; retain copyright
and license notices when distributing.

## 6. Reference materials (local only, never distributed)

FFmpeg sources/documentation serve solely as behavioral ground truth and public-API
usage reference in local development directories (`.gitignore`d); they are not committed
and not shipped in any package. No FFmpeg source code has been copied, translated or
adapted into this project.

## 7. Codec implementation & patent licensing boundary

### 7.1 Scope of the project's own code

The project's own code **contains no codec algorithm implementation**. Its
media-pipeline code falls into the four categories below; other own code (audio DSP
effects, UI controls, network/SSRF guards) likewise contains no codec implementation:

| Category | Content | Boundary |
| --- | --- | --- |
| Function bindings | P/Invoke / `[LibraryImport]` declarations and loaders | Declare third-party public API signatures only; contain none of the callee's implementation |
| Pipeline orchestration | Backend selection/fallback, session lifecycle, DI composition | Pure scheduling logic |
| Frame scheduling | Frame pools, clock sync, seek, zero-copy interop and presentation | Move/synchronize decoded pixels; never produce pixels |
| Container parsing | MP4 etc. container-structure parsing (`Formats.MP4`) | Read container structure; forward compressed packets untouched; never parse or decode the compressed bitstream (no entropy decoding, transforms, motion compensation or reference-frame reconstruction) |

All compression/decompression is performed by execution bodies outside this project:
OS built-in components (Media Foundation, MediaCodec, AVFoundation), GPU drivers, or
third-party shared libraries deployed by the integrator (FFmpeg, libvlc).

### 7.2 Patent licensing

The project's Apache-2.0 license covers only its own code's copyright and its
contributors' own patent claims. It **does not grant, nor imply any grant of**, any
license to third-party codec standard patents (including but not limited to H.264/AVC,
H.265/HEVC, AAC, and formats claimed to be royalty-free such as AV1); the scope of any
royalty-free patent license is governed by its own license text. Such patents are
administered independently by their owners/pools (e.g. Via Licensing Alliance, Access Advance).

The integrator's/distributor's obligations depend on the actual distribution and usage
model. Factual classification of common scenarios (not legal conclusions):

| Scenario | Factual classification |
| --- | --- |
| Decoding through OS components or GPU drivers | The codec implementation is supplied by the operating system or hardware platform; this project does not distribute that implementation. Whether applicable patent licenses cover the integrator's or distributor's activities depends on the relevant platform terms, patent rights, jurisdiction and usage model; no downstream patent authorization is implied by this integration |
| Deploying FFmpeg/libvlc shared libraries and distributing them with a product | That distribution involves binaries containing codec implementations; LGPL obligations (Sections 1–3) and any standard-patent licensing assessment fall on the distributor |
| Personal consumer use by end users | Some patent-pool terms separately cover consumers' personal non-commercial use; refer to each pool's current license text |

Whether a patent license is needed, and which one, depends on the codecs enabled, the
distribution model, volume and jurisdictions (patents are territorial and standards'
patent terms differ). **Assessing and obtaining any required licenses is the
responsibility of the integrator/distributor**; verify current terms with the relevant
pools, patent owners or legal counsel.

### 7.3 Backend boundary

Every backend is an optional, non-core component that can be removed entirely without
affecting the core contracts or other backends. Backend code only calls publicly
documented APIs of the OS, GPU driver or third-party library — no reverse engineering,
modification or incorporation of their internals.

---

> This file is an engineering-level factual disclosure and compliance notice, not legal
> advice. For commercial distribution, have legal counsel evaluate your specific product
> model and target markets.