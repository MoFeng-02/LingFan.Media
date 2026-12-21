#include "napi_bridge_internal.h"

#include <cstdint>
#include <cstring>
#include <dlfcn.h>
#include <hilog/log.h>

using CapsFn = int (*)(const char* mime, int category);
using CapsNameFn = const char* (*)();
static CapsFn g_caps = nullptr;
static CapsNameFn g_capsName = nullptr;
using CapsDumpFn = int (*)(const char* dir);
static CapsDumpFn g_capsDump = nullptr;
using GpuProbeFn = int (*)(const char* dir);
static GpuProbeFn g_gpuProbe = nullptr;
using VulkanSurfaceFn = int (*)(void* window, const char* dir);
static VulkanSurfaceFn g_vulkanSurface = nullptr;

static void EnsureCapsLoaded()
{
    EnsureLoaded();
    if (g_handle == nullptr || g_caps != nullptr) return;
    g_caps = reinterpret_cast<CapsFn>(dlsym(g_handle, "probe_caps"));
    g_capsName = reinterpret_cast<CapsNameFn>(dlsym(g_handle, "probe_caps_name"));
    g_capsDump = reinterpret_cast<CapsDumpFn>(dlsym(g_handle, "probe_caps_dump"));
    g_gpuProbe = reinterpret_cast<GpuProbeFn>(dlsym(g_handle, "probe_gpu_probe"));
    g_vulkanSurface = reinterpret_cast<VulkanSurfaceFn>(dlsym(g_handle, "probe_vulkan_surface"));
}

napi_value Platform(napi_env env, napi_callback_info info)
{
    EnsureLoaded();
    int result = -1;
    if (g_handle != nullptr) {
        using PlatformFn = int (*)();
        auto fn = reinterpret_cast<PlatformFn>(dlsym(g_handle, "probe_platform"));
        if (fn != nullptr) result = fn();
    }
    napi_value ret = nullptr;
    napi_create_int32(env, result, &ret);
    return ret;
}

// vulkanSurface(dir) -> 0 已呈现一帧纯色；其余见 probe_vulkan_surface 报告
napi_value VulkanSurface(napi_env env, napi_callback_info info)
{
    size_t argc = 1;
    napi_value args[1] = { nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char dir[1024] = {0};
    size_t len = 0;
    if (argc > 0) napi_get_value_string_utf8(env, args[0], dir, sizeof(dir) - 1, &len);
    EnsureCapsLoaded();
    int code = -3;
    if (g_vulkanSurface != nullptr) code = g_vulkanSurface(g_window, dir);
    OH_LOG_INFO(LOG_APP, "vulkanSurface window=%{public}p code=%{public}d", g_window, code);
    napi_value ret = nullptr;
    napi_create_int32(env, code, &ret);
    return ret;
}

// gpuProbe(dir) -> 0 已写出 dir/gpu-report.txt；-1 目录为空；-2 异常；-3 导出缺失
napi_value GpuProbe(napi_env env, napi_callback_info info)
{
    size_t argc = 1;
    napi_value args[1] = { nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char dir[1024] = {0};
    size_t len = 0;
    if (argc > 0) napi_get_value_string_utf8(env, args[0], dir, sizeof(dir) - 1, &len);
    EnsureCapsLoaded();
    int code = -3;
    if (g_gpuProbe != nullptr) code = g_gpuProbe(dir);
    OH_LOG_INFO(LOG_APP, "gpuProbe dir=%{public}s code=%{public}d", dir, code);
    napi_value ret = nullptr;
    napi_create_int32(env, code, &ret);
    return ret;
}

// capsDump(dir) -> 0 已写出 dir/caps-report.txt；-1 写失败；-2 异常；-3 导出缺失
napi_value CapsDump(napi_env env, napi_callback_info info)
{
    size_t argc = 1;
    napi_value args[1] = { nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char dir[1024] = {0};
    size_t len = 0;
    if (argc > 0) napi_get_value_string_utf8(env, args[0], dir, sizeof(dir) - 1, &len);
    EnsureCapsLoaded();
    int code = -3;
    if (g_capsDump != nullptr) code = g_capsDump(dir);
    OH_LOG_INFO(LOG_APP, "capsDump dir=%{public}s code=%{public}d", dir, code);
    napi_value ret = nullptr;
    napi_create_int32(env, code, &ret);
    return ret;
}

// caps(mime, category) -> {code, name}：code 1=硬件命中 0=非硬件 -1=无匹配 -2=异常
napi_value Caps(napi_env env, napi_callback_info info)
{
    size_t argc = 2;
    napi_value args[2] = { nullptr, nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char mime[128] = {0};
    size_t len = 0;
    napi_get_value_string_utf8(env, args[0], mime, sizeof(mime) - 1, &len);
    int32_t category = 0;
    if (argc > 1) napi_get_value_int32(env, args[1], &category);
    EnsureCapsLoaded();
    int code = -2;
    const char* name = "";
    if (g_caps != nullptr) {
        code = g_caps(mime, category);
        if (g_capsName != nullptr) name = g_capsName();
    }
    napi_value obj = nullptr;
    napi_create_object(env, &obj);
    napi_value vCode = nullptr;
    napi_create_int32(env, code, &vCode);
    napi_set_named_property(env, obj, "code", vCode);
    napi_value vName = nullptr;
    napi_create_string_utf8(env, name ? name : "", NAPI_AUTO_LENGTH, &vName);
    napi_set_named_property(env, obj, "name", vName);
    OH_LOG_INFO(LOG_APP, "caps %{public}s cat=%{public}d code=%{public}d name=%{public}s", mime, category, code, name ? name : "");
    return obj;
}

napi_value LastError(napi_env env, napi_callback_info info)
{
    EnsureLoaded();
    napi_value ret = nullptr;
    napi_create_string_utf8(env, g_error ? g_error : "", NAPI_AUTO_LENGTH, &ret);
    return ret;
}
