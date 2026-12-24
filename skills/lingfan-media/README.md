# LingFan.Media Skill

这个 Skill 教外部开发者和 AI 编码代理正确使用 LingFan.Media 的 NuGet 包。

它面向**应用使用方**，不是核心仓库维护者的第二套规则。

## 覆盖内容

- 为无头处理或平台播放选择正确的包
- 通过依赖注入注册服务
- 打开文件、网络和流媒体源
- 处理后端回退
- 安全消费解码后的视频与音频帧
- 尊重借用帧的寿命与所有权
- 避开无头渲染、异步边界、原生依赖和平台选择上的常见错误
- 交付前检查生成的接入代码

## 文件

```text
lingfan-media/
├── SKILL.md
├── README.md
├── references/
│   ├── package-selection.md
│   ├── frame-consumption.md
│   └── integration-checklist.md
└── examples/
    ├── headless-file-analysis.cs
    └── backend-fallback.cs
```

`SKILL.md` 是代理入口。`references/` 下的文件按需加载。`examples/` 下的文件是可复制的起点，不是第二份公共 API 参考。

## 安装到支持 Agent Skills 的客户端

把 `lingfan-media` 目录复制到客户端的 skills 目录，保持 `SKILL.md` 直接位于其中。具体位置随客户端而定。

常见位置：

- Claude Code：`.claude/skills/lingfan-media/`
- GitHub Copilot：`.github/skills/lingfan-media/`
- 支持用户级 skills 目录的客户端：放到该位置

若客户端不自动发现新 Skill，重启或重新加载。

## 使用

安装后，代理应在请求涉及 LingFan.Media 接入时发现本 Skill。支持按名显式调用的客户端也可以直接点名。

示例请求：

- “把 LingFan.Media 加进我的 .NET 控制台应用，从 MP4 解码帧。”
- “用 FFmpeg 和 Media Foundation 回退配置 LingFan.Media。”
- “检查这段播放器代码有没有帧生命周期 bug。”
- “按我的目标平台选渲染器和音频输出。”

人类读者先看 `references/package-selection.md`，再复制 `examples/headless-file-analysis.cs`，最后过一遍 `references/integration-checklist.md`。

## 校验

本 Skill 遵循 Agent Skills 格式。从仓库根目录用参考验证器校验：

```bash
agentskills validate skills/lingfan-media
```

验证器检查 frontmatter、命名和必需结构，不编译 C# 示例；示例另按当前源码与样例核对。

## 范围与更新

本 Skill 把平台状态和精确签名指向仓库文档与生成的 API 参考。若与当前仓库冲突，以仓库为准并更新本 Skill。

库面向 .NET 10 且仍在活跃开发。FFmpeg、LibVLC、Linux VAAPI 组件等原生依赖仍是应用的部署责任。
