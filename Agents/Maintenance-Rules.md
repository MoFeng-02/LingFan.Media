# LingFan.Media Maintenance Rules

For all maintainers and AI assistants. Before changing code, read the target module, a comparable existing implementation, its contracts, tests and project file. **The in-repository implementation comes first**; external conventions do not replace behavior already established by the code. If this file disagrees with `LingFan.Media.slnx`, `global.json`, `Directory.Build.props`, a `csproj` or a workflow, verify the repository facts and correct the documentation rather than copying a stale description.

Maintainers and AI assistants maintain these rules together. Rule changes require the lead maintainer's explicit approval.

## 1. Project boundaries and data flow

LingFan.Media provides media sources, demuxing, decoding, frame routing, audio/video output and host presentation adapters. Full composition or effects pipelines, transcoding, remuxing, encoders and complete player features such as playlists and control bars are outside the core scope; consumers can build them on the frame boundary. Final presentation targets a host surface; the core does not create native windows.

Main data paths:

- Video: `IMediaSource` → `IMediaDemuxer` → `IVideoDecoder` → `IFrameChannel` → `IFrameSink` / `IVideoRenderer`. Headless processing and UI presentation share the same frame channel; do not add a second delivery path.
- Audio: decoded frames go directly to `IAudioOutput`. When an audio output is present, the synchronizer calibrates the master clock from audio submission progress or the device playback position; otherwise it uses the media clock. Video presentation follows the selected clock.
- Each `IMediaPlayer` creates an isolated session in `OpenAsync`. Clocks, buffers and pipelines are not shared between players.

`IFrameSink.OnFrame` and `IMediaPlayer.VideoFrameAvailable` provide a read-only borrowed frame. Receivers must not dispose or retain the supplied frame. To use frame data beyond the callback, obtain a new frame inside the callback through an explicit API such as `TryCopy` or `TryClone`, then release it according to that frame's contract. The pipeline still returns or disposes the original frame.

## 2. Dependencies and composition

- `LingFan.Media.Abstractions` contains cross-layer interfaces, enums, neutral data/resource models and their ownership semantics, not concrete backends or playback orchestration. Apart from the BCL, it references only `Microsoft.Extensions.DependencyInjection.Abstractions` and `Microsoft.Extensions.Logging.Abstractions`. Public signatures must not expose concrete backend, rendering API or UI types.
- `LingFan.Media.Core` owns sessions, clocks, buffering and playback orchestration without referencing concrete backends or UI. `LingFan.Media.Playback` owns backend grouping and fallback. `LingFan.Media.Extensions` provides the core DI entry point `AddLingFanMedia()`; backend and platform components are registered by their own `AddXxx()` extensions.
- Group backend factories by name, never by indexes across separate DI collections. Registration order determines fallback order. Backend selection happens while opening media and successful selections are cached. Cancellation stops the attempts; if every candidate fails, throw `MediaBackendUnsupportedException`.
- The default `IMediaPlayerFactory` registration is Singleton and the `IMediaPlayer` DI registration is Transient. Every factory `Create()` returns a new player instance. Backend-selection caches may be shared; session state must not be placed in factories or mutable global objects.
- Audio-only and video-only compositions are valid. Renderer factories and audio output factories may be absent; do not create empty implementations merely to fill the other path.
- Neutral interfaces, enums and models shared across layers belong in `LingFan.Media.Abstractions`; code reused only within one implementation layer stays in that layer or its shared implementation project. Public frame-resource contracts must not depend on one GPU API. Concrete GPU resources and interop implementations belong in GPUShare or rendering code, and `LingFan.Media.Video` must not reference GPU resources, device contexts or GPU API enums.
- Renderers do not reference UI projects, and decoders do not reference renderers. `LingFan.Media.Core` and the other libraries under `src/Infrastructure/` do not reference Avalonia or any other UI framework. UI host integrations (Avalonia, AwAUI, MAUI) live in the separate `LingFan.Media.UI` repository and depend on the NuGet packages published here, never the reverse. Check dependency direction before adding a project reference.

## 3. Lifetime, threading and asynchronous code

These are existing contracts. Check every implementation and caller before changing them:

- `OpenAsync`, `SeekAsync` and `DisposeAsync` perform real I/O or resource cleanup; pass cancellation tokens according to their signatures. Repeated `OpenAsync` first releases the previous session.
- `PlayAsync` and `PauseAsync` change in-memory state and may return `Task.CompletedTask`. `StopAsync` only requests a stop; it does not mean pipeline threads have exited. Bounded thread joining happens during disposal.
- Pipeline `Stop` does not wait for threads. Synchronous `Dispose` has its own cleanup path and must not invoke `DisposeAsync` through `.GetResult()` or `.Wait()`.
- `IVideoRenderer.Attach` / `Detach` belong to the UI thread; `Present` / `Clear` belong to the render thread. `Present` consumes the frame synchronously, completes required uploads or copies before returning, and must not access the supplied frame after it returns.
- `IAudioOutput.Initialize` / `Submit` are synchronous. `Submit` does not take frame ownership and only copies PCM synchronously; bounded native backpressure is allowed when the output buffer is full.
- Keep `ValueTask` on the `DecodeAsync` hot path. Clocks and synchronizers use `lock` / `Interlocked`; state shared across `await` uses asynchronous synchronization. Never `await` inside `lock`.
- Dedicated-thread handoffs, synchronous native callbacks, native backpressure and bounded waits during synchronous disposal are established boundaries; do not mechanically convert them to async. Elsewhere, do not hide blocking behind `.Result`, `.Wait()` or `GetAwaiter().GetResult()`.

For stutter, frame jumps, corrupted output or startup delay, inspect queue ordering, clock interpolation, thread affinity, decoder input/output contracts and real I/O blocking before changing asynchronous code. Do not use `Task.Run` to conceal state or threading defects.

## 4. Platform and native code

- Shared projects do not use platform `#if` branches. Use runtime capability checks or platform registration; platform differences stay in their implementations, and common callers do not duplicate those branches.
- Native interop uses `[LibraryImport]`, not `[DllImport]`. Objects with thread affinity are accessed only on their creating thread or designated scheduler.
- Keep availability checks, capability prechecks and actual execution results separate. Do not replace normal capability selection with exception-driven probing.
- Prefer zero-copy GPU paths and retain CPU fallback. Both paths must preserve pixel format, dimensions and timestamp semantics.

## 5. Builds and code organization

Use the SDK pinned by `global.json`. The root build configuration applies `net10.0`, nullable references, implicit usings, the latest language version, documentation generation and AOT/trimming analysis, with warnings treated as errors. Native AOT publishing is enabled by host or probe projects; library projects remain analyzable and trimmable.

Common commands:

| Purpose | Command |
|---|---|
| Full build | `dotnet build LingFan.Media.slnx -c Release` |
| One test project | `dotnet test --project Test/<Name>.Tests/<Name>.Tests.csproj` |
| All tests locally | `dotnet test --solution LingFan.Media.slnx` |
| Filter tests | Append `--filter "FullyQualifiedName~ParseStts"` |
| Coverage | `dotnet test --project <csproj> -- --coverlet --coverlet-output-format cobertura` |
| Run a probe | `dotnet run --project Tools/<ProbeProject>` |

Tests use Microsoft.Testing.Platform. A single project requires `--project`; do not pass a bare `csproj`. `--solution` accepts only `.slnx`, and test commands do not use `--nologo`. CI does not test the whole main solution: on Windows it enumerates `Test/*.Tests` and runs each project separately so Android workloads do not affect managed tests.

Name code files by responsibility and place them in the corresponding subdirectories. New files should follow the organization of comparable modules at the same layer. A library project root retains its project file, global usings and entry files that must remain at the root; other implementation code belongs in subdirectories. Similar modules should use consistent directory and file names rather than parallel classifications for the same responsibility.

**Up to 300 total lines is the recommended file size**; at that point, check whether responsibilities can be separated. **500 lines, including comments and blank lines, is the upper limit.** Above the recommended size, prefer splitting by responsibility rather than removing necessary comments or compressing normal formatting. Manage package versions centrally in `Directory.Packages.props`.

## 6. Tests and probes

- Test projects live in `Test/<AssemblyUnderTest>.Tests/`, one per assembly under test. Probes live under `Tools/`; neither tests nor probes belong under `src/`, which holds production libraries only. Register test projects only in the main solution, not in packaging solutions. Shared fakes belong in `LingFan.Media.TestSupport`, which is not a test project.
- Keep the existing test stack: `xunit.v3.mtp-v2`, `AwesomeAssertions`, `NSubstitute` and `coverlet.MTP`. Do not add another `global.json` under `Test/`.
- A nested `Directory.Build.props` must explicitly import the root file. The test directory then disables XML documentation generation and AOT/trimming analysis while retaining warnings as errors.
- Pass `TestContext.Current.CancellationToken` to test calls that accept a `CancellationToken`. Use `InternalsVisibleTo` for internal implementation tests rather than making types `public`.
- Define what a failure proves before writing a test. Derive expected values from specifications or independent calculations, not from the implementation under test. For a new test, temporarily introduce the corresponding defect to confirm failure, then restore it and confirm success.
- Use unit tests for clocks, queues, format parsing and grouping logic. Use probes under `Tools/` for real GPUs, audio devices, windows and platform paths. Coverage identifies gaps; it is not a standalone gate.

## 7. Shared build logic and documentation

Shared MSBuild logic lives in `Targets/<category>/`. `Directory.Build.props` uses a chained `CustomAfterMicrosoftCommonTargets` import; add new checks to that chain rather than creating another global injection point. Keep one source file per generated asset, and use committed fallback artifacts when optional tools are unavailable. Packages contain `lib` content and explicitly declared package files, not build scripts or intermediate inputs.

Public API documentation is generated from public signatures and `///` comments in `LingFan.Media.Abstractions` and `LingFan.Media.Extensions`:

```powershell
Set-Location docs
pnpm install --frozen-lockfile
pnpm docs:gen       # after changing public contracts or XML comments; skip for guide-only edits
pnpm docs:check
pnpm docs:build
```

Do not hand-edit `docs/api/`, `docs/zh/api/`, `docs/api/manifest.json` or `docs/.vitepress/api-sidebar.json`. Pages under `docs/guide/` and `docs/zh/guide/` are handwritten; use real `sources` and `symbols` frontmatter and keep English and Chinese pages aligned. After public contract changes, commit the generated output with the source changes; the pull-request workflow checks the committed output before regeneration. Link to existing pages for repeated facts instead of copying them. See `docs/scripts/README.md` for the complete documentation workflow.

## 8. Changes, commits and releases

1. Identify the owning layer, then read its implementation and tests before editing.
2. Run the full build and affected tests. When public contracts or documentation change, also run documentation checks, generation and the site build.
3. Review the diff for local paths, credentials, temporary diagnostic text and unrelated formatting. Separate structural changes from behavioral changes.
4. Follow `Writing-Rules.md` for commit messages. Work on a topic branch and open a pull request; changes enter `main` only through merged pull requests, never by direct commits or pushes. Force pushes and rewriting pushed history require the lead maintainer's explicit approval.
5. Before merging, review the pull request's CI results from `.github/workflows/test.yml` and the relevant documentation workflows. Fix failures, or judge per change whether a failing check is non-blocking; do not merge with unexplained failures.

`.github/workflows/nuget_build.yml` handles releases: both stable versions and versions with a prerelease suffix pack from `nuget.slnx`; the suffix only changes the version and marks the GitHub Release as a prerelease. Pushing a `v*` tag creates a GitHub Release; manual runs can pack only or publish. Treat the workflow as the source for versions and exact steps rather than duplicating them in other documents.
