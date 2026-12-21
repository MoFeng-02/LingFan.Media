using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LingFan.Media.Composition;

namespace LingFan.Media.Extensions;

/// <summary>
/// 按 <see cref="MediaOptions.DefaultVideoRenderer"/> / <see cref="MediaOptions.DefaultAudioOutput"/>
/// 从已注册工厂中选定默认实现。
/// </summary>
/// <remarks>
/// 选择是加性的：未配置（null）保持「最后注册者胜出」的原有行为；配置的类型匹配不到已注册实现时
/// 记录警告并同样回退到最后注册者，不抛异常、不改变宿主已有的注册顺序。
/// </remarks>
internal static class DefaultFactoryResolver
{
    /// <summary>选定优先工厂；无注册返回 null，未配置或未匹配时回退到最后注册者。</summary>
    /// <typeparam name="T">工厂契约类型（如 <c>IVideoRendererFactory</c>）。</typeparam>
    /// <param name="services">服务提供者。</param>
    /// <param name="preferredType">配置的默认工厂具体类型（可为 null）。</param>
    /// <param name="kind">日志中的类别名（如「视频渲染器」）。</param>
    /// <returns>选中的工厂实例；该契约无注册时为 null。</returns>
    public static T? Resolve<T>(IServiceProvider services, Type? preferredType, string kind) where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);

        List<T> registered = [];
        foreach (T factory in services.GetServices<T>())
            registered.Add(factory);
        if (registered.Count == 0)
            return null;

        T fallback = registered[^1];
        if (preferredType is null)
            return fallback;

        // 同类型重复注册时以最后注册者为准，与未配置默认类型时的胜出规则一致。
        for (int i = registered.Count - 1; i >= 0; i--)
        {
            if (preferredType.IsInstanceOfType(registered[i]))
                return registered[i];
        }

        services.GetService<ILoggerFactory>()
            ?.CreateLogger(typeof(DefaultFactoryResolver).FullName!)
            .LogWarning(
                "媒体选项指定的默认{Kind}类型 {PreferredType} 未匹配任何已注册的 {Contract} 实现，回退到最后注册的 {FallbackType}。",
                kind, preferredType.FullName, typeof(T).Name, fallback.GetType().FullName);
        return fallback;
    }
}
