---
title: "组合根扩展"
generated: true
generator: "scripts/gen-api.mjs"
---
# 组合根扩展

组合根：依赖注入注册入口（AddLingFanMedia 与各模块 Add* 扩展）。

## 类型目录

| 类型 | 类别 | 摘要 |
| --- | --- | --- |
| [`BackendStubs`](/zh/api/extensions/stubs-backendstubs) | class | 不支持后端的桩 DI 扩展方法（GStreamer / WebRTC）。 |
| [`GStreamerOptions`](/zh/api/extensions/stubs-backendstubs) | class | GStreamer 后端配置选项（桩；该后端不支持，类型仅用于保持 API 形状）。 |
| [`MediaBuilderPipelineExtensions`](/zh/api/extensions/registration-mediabuilderpipelineextensions) | class | `MediaBuilder` 的管线后处理配置扩展（组合根侧）。 |
| [`ModuleExtensions`](/zh/api/extensions/discovery-moduleextensions) | class | 各子模块内部服务注册的辅助扩展方法。 |
| [`ServiceCollectionExtensions`](/zh/api/extensions/registration-servicecollectionextensions) | class | DI 注册主入口。提供 `AddLingFanMedia(IServiceCollection, Action{MediaOptions})` 扩展方法注册核心媒体服务。 |
| [`WebRTCOptions`](/zh/api/extensions/stubs-backendstubs) | class | WebRTC 后端配置选项（桩；该后端不支持，类型仅用于保持 API 形状）。 |
