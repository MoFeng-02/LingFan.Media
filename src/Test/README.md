# 单元测试层

逻辑测试。与 `src/Tools/` 探针分工：这里测「算得对不对」，探针测「跑得通不通」。

## 新增测试工程

1. 建目录 `src/Test/<被测程序集>.Tests/`，一个被测程序集一个工程。
2. 复制现有工程的 csproj，改 `<ProjectReference>` 指向被测程序集，其余不动。
3. 被测程序集若以 `internal` 为主，在其 csproj 加 `<ItemGroup><InternalsVisibleTo Include="<被测程序集>.Tests" /></ItemGroup>`，不要提升为 `public`。
4. 在 `LingFan.Media.slnx` 的 `/Test/` 文件夹下登记工程路径。
5. 不要加进 `nuget.slnx`。

工程配置由 `src/Test/Directory.Build.props` 统一提供，它透传仓库根 props 后关掉测试工程不适用的项：`GenerateDocumentationFile`（测试类不写 `///`）、`IsAotCompatible`、Trim/AOT Analyzer、`IsPackable`。`TreatWarningsAsErrors` 保留。

`src/Test/LingFan.Media.TestSupport/` 不是测试工程，是各测试工程共用的替身与字节构造器（`MemoryMediaStream`、`FullBoxPayload`）。它不被 `dotnet test` 发现，只被引用；新增跨工程共用的替身放这里，不要在每个工程里复制一份。

现有工程：

| 工程 | 被测程序集 |
| --- | --- |
| `LingFan.Media.Abstractions.Tests` | `LingFan.Media.Abstractions` |
| `LingFan.Media.Audio.Tests` | `LingFan.Media.Audio` |
| `LingFan.Media.Core.Tests` | `LingFan.Media.Core` |
| `LingFan.Media.Extensions.Tests` | `LingFan.Media.Extensions`、`LingFan.Media.Composition` |
| `LingFan.Media.Formats.Tests` | `LingFan.Media.Formats` |
| `LingFan.Media.Formats.MP4.Tests` | `LingFan.Media.Formats.MP4` |
| `LingFan.Media.Playback.Tests` | `LingFan.Media.Playback` |
| `LingFan.Media.Sources.Tests` | `LingFan.Media.Sources` |
| `LingFan.Media.Video.Tests` | `LingFan.Media.Video` |

## 目录

测试工程内按被测源码的功能域分子目录，与源码同名同层，禁止把用例文件平铺在工程根。`Foo/Bar.cs` 的用例放 `Foo/BarTests.cs`。工程根只留 csproj 与被测面单一时的少量全局文件。

被测程序集的子目录结构就是分类依据，不要另发明一套。

## 运行

```bash
# 单个工程
dotnet test --project src/Test/LingFan.Media.Core.Tests/LingFan.Media.Core.Tests.csproj

# 全部（逐个工程；--project 只接受一个参数）
for p in src/Test/*.Tests; do dotnet test --project "$p" || break; done

# 过滤
dotnet test --project <csproj> --filter "FullyQualifiedName~ParseStts"
dotnet test --project <csproj> --filter "Category!=RequiresGPU"

# 覆盖率，产物落仓库根 TestResults/（已被 .gitignore 覆盖）
dotnet test --project <csproj> -- --coverlet --coverlet-output-format cobertura
```

不要用 `dotnet test --solution LingFan.Media.slnx` 跑全量：该解决方案含 Android 与 MAUI 工程，需要 `android`／`maui` 工作负载，为了跑纯托管测试去装几个 GB 的工作负载不划算，且移动端工具链问题会把逻辑层测试判红。CI 闸门 `.github/workflows/test.yml` 同样按目录枚举逐个工程跑，`src/Test/` 是「有哪些测试工程」的唯一真源——不要为了跑测试再加一个只含测试的 `.slnx`，那会让登记出现两份、新增工程时容易漏改。

MTP 模式的语法约束：

- 指定工程用 `--project`，写 `dotnet test <csproj>` 报 `MSB1001`；`--project` 只接受一个参数，传两个报 `Option '--project' expects a single argument but 2 were provided.`。
- `--filter` 用 VSTest 风格字符串；xUnit 原生的 `/*/*/T/x` 在 MTP 下无效（跑零个测试、退出码 8）。
- 不带 `--nologo`，它会被转发给测试宿主并报 `未知选项`。
- 仓库根 `global.json` 必须有 `"test": { "runner": "Microsoft.Testing.Platform" }`；本目录不放 `global.json`，子目录的会遮蔽根 SDK 锁定。

## 写用例

写之前先答「它红的时候，代码坏在哪」。答不出来的不写。

按被测面选类型：

| 被测面 | 本仓模块 | 必配 |
| --- | --- | --- |
| 解析不可信输入 | `Formats.MP4`、`Sources` | 契约、边界、对抗 |
| 状态机与并发 | `Core/Clock`、`Core/Buffer`、`Pipeline` | 契约、不变量、边界 |
| 纯计算工具 | 表解析器、字节读写 | 契约、边界 |

通用条文见仓库根 `rules/.rules.md` 第 10 节。本仓落地要求：

- **对抗 fail-closed**：坏输入显式拒绝，拒绝后状态逐字段原样。不许半恢复、不许把内部异常漏给调用方、不许静默返回默认值。
- **期望值不复述实现**：不在测试里重写一遍算法。字节级用例的期望值来自 MP4 规范或手算常量。
- **证伪自检**：改坏对应实现确认用例变红，再还原确认恢复绿。没做过的「测试通过」不成立。
- **对称维度两边都要有中间取值**：只断言四角、只断言首末元素，是最容易自欺的形态——边界点在错误公式下常常恰好落到正确位置。x 与 y、行与列、起与末，每个维度都要有中间断言。
- **断言事件快照，不断言事后状态**：异步推进的对象在事后查看时往往已被后续步骤推高，阈值算错也看不出来。
- **隔离**：用例间无共享可变状态、无顺序依赖。
- **只断言确定性部分**：不断言墙钟推进量，不测并发吞吐。
- **优先真实对象**：`MemoryMediaStream` 这类内存流比 mock 更能表达「读到一半流结束」。
- **断言信息要能定位问题**，不断言私有实现细节。
- 接受 `CancellationToken` 的调用必须传 `TestContext.Current.CancellationToken`（analyzer `xUnit1051`），否则因 `TreatWarningsAsErrors` 编译失败。惯例：`private static CancellationToken Ct => TestContext.Current.CancellationToken;`。
- 注释里的特殊符号受 `Targets/Quality/CommentSymbolGate.targets` 约束（`LFM0001`）。引用标准章节写「第 8.8 节」，不要写 `§8.8`。
- 覆盖率只用来找从未被执行的代码路径，不为数字补空测试。

## 边界

进这里的前提是结果只由输入字节或状态决定、与真实设备无关。需要真 GPU、真声卡、真解码器、真网络才成立的判据留在探针；凡需 `[Trait("Category","RequiresGPU")]` 才能跑的，不写成单元测试。
