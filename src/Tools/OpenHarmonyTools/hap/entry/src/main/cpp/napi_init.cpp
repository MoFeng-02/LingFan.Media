// NAPI 薄壳：dlopen 托管 NativeAOT 共享库（libohosdecodeprobe.so），转发探针入口。
// 媒体逻辑全部在 C# 侧；本壳只做句柄搬运与参数转换，不含业务逻辑。
#include "napi/native_api.h"
#include <hilog/log.h>
#include <dlfcn.h>
#include <cstring>
#include <thread>
#include <ace/xcomponent/native_interface_xcomponent.h>
#include <native_window/external_window.h>
#include <cstdlib>

#include "napi_bridge_internal.h"

#undef LOG_TAG
#define LOG_TAG "LingFanProbe"

using RunFn = int (*)(const char* path, int timeoutSeconds);
using RunWindowFn = int (*)(const char* path, int timeoutSeconds, void* window);
using ReportFn = const char* (*)();
using PlatformFn = int (*)();

void* g_handle = nullptr;
static RunFn g_run = nullptr;
static RunWindowFn g_runWindow = nullptr;
static ReportFn g_report = nullptr;
static PlatformFn g_platform = nullptr;
const char* g_error = "";
void* g_window = nullptr;  // XComponent OnSurfaceCreated 给的 OHNativeWindow

void EnsureLoaded()
{
    if (g_handle != nullptr) return;
    // 鸿蒙 dlopen 按 lib 前缀查找：托管产物须以 libohosdecodeprobe.so 命名放入 libs/<abi>/。
    g_handle = dlopen("libohosdecodeprobe.so", RTLD_NOW | RTLD_GLOBAL);
    if (g_handle == nullptr) {
        g_error = dlerror();
        OH_LOG_ERROR(LOG_APP, "dlopen failed: %{public}s", g_error ? g_error : "(null)");
        return;
    }
    g_run = reinterpret_cast<RunFn>(dlsym(g_handle, "probe_run"));
    g_runWindow = reinterpret_cast<RunWindowFn>(dlsym(g_handle, "probe_run_window"));
    g_report = reinterpret_cast<ReportFn>(dlsym(g_handle, "probe_last_report"));
    g_platform = reinterpret_cast<PlatformFn>(dlsym(g_handle, "probe_platform"));
    if (g_run == nullptr || g_report == nullptr || g_platform == nullptr) {
        g_error = dlerror();
        OH_LOG_ERROR(LOG_APP, "dlsym failed: %{public}s", g_error ? g_error : "(null)");
    }
}

static napi_value Run(napi_env env, napi_callback_info info)
{
    size_t argc = 2;
    napi_value args[2] = { nullptr, nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);

    char path[1024] = {0};
    size_t pathLen = 0;
    napi_get_value_string_utf8(env, args[0], path, sizeof(path) - 1, &pathLen);
    int32_t timeout = 120;
    if (argc > 1) napi_get_value_int32(env, args[1], &timeout);

    EnsureLoaded();
    int result = -999;
    if (g_run != nullptr) {
        OH_LOG_INFO(LOG_APP, "probe_run start: %{public}s timeout=%{public}d", path, timeout);
        result = g_run(path, timeout);
        OH_LOG_INFO(LOG_APP, "probe_run done: %{public}d", result);
    }
    napi_value ret = nullptr;
    napi_create_int32(env, result, &ret);
    return ret;
}

// XComponent surface 生命周期：OnSurfaceCreated 给 OHNativeWindow，存全局供上屏探针用。
static void OnSurfaceCreated(OH_NativeXComponent* component, void* window)
{
    g_window = window;
    OH_LOG_INFO(LOG_APP, "surface created: window=%{public}p", window);
}
static void OnSurfaceDestroyed(OH_NativeXComponent* component, void* window)
{
    if (g_window == window) g_window = nullptr;
    OH_LOG_INFO(LOG_APP, "surface destroyed");
}
static void OnSurfaceChanged(OH_NativeXComponent* component, void* window) {}
static void DispatchTouchEvent(OH_NativeXComponent* component, void* window) {}

static OH_NativeXComponent_Callback g_xcb = {
    .OnSurfaceCreated = OnSurfaceCreated,
    .OnSurfaceChanged = OnSurfaceChanged,
    .OnSurfaceDestroyed = OnSurfaceDestroyed,
    .DispatchTouchEvent = DispatchTouchEvent,
};

// attach(surfaceId)：ArkTS 传 XComponent surfaceId，native 经 CreateNativeWindowFromSurfaceId 建窗口。
static napi_value Attach(napi_env env, napi_callback_info info)
{
    size_t argc = 1;
    napi_value args[1] = { nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char sid[64] = {0};
    size_t len = 0;
    napi_get_value_string_utf8(env, args[0], sid, sizeof(sid) - 1, &len);
    uint64_t surfaceId = strtoull(sid, nullptr, 10);
    int32_t rc = -1;
    OHNativeWindow* window = nullptr;
    if (surfaceId != 0) {
        rc = OH_NativeWindow_CreateNativeWindowFromSurfaceId(surfaceId, &window);
        if (rc == 0 && window != nullptr) {
            if (g_window != nullptr) OH_NativeWindow_DestroyNativeWindow(static_cast<OHNativeWindow*>(g_window));
            g_window = window;
        }
    }
    OH_LOG_INFO(LOG_APP, "attach surfaceId=%{public}s rc=%{public}d window=%{public}p", sid, rc, window);
    napi_value ret = nullptr;
    napi_create_int32(env, rc, &ret);
    return ret;
}

    // runWindow(path, timeout, useSurface)：useSurface=0 时解码帧入共享 RGBA 缓冲
    // （ArkTS PixelMap 渲染），不触碰 NativeWindow；后台线程跑避免阻塞 UI。
static napi_value RunWindow(napi_env env, napi_callback_info info)
{
    size_t argc = 3;
    napi_value args[3] = { nullptr, nullptr, nullptr };
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    char path[1024] = {0};
    size_t pathLen = 0;
    napi_get_value_string_utf8(env, args[0], path, sizeof(path) - 1, &pathLen);
    int32_t timeout = 120;
    if (argc > 1) napi_get_value_int32(env, args[1], &timeout);
    int32_t useSurface = 0;
    if (argc > 2) napi_get_value_int32(env, args[2], &useSurface);
    EnsureLoaded();
    int result = -999;
    if (g_runWindow != nullptr) {
        void* w = (useSurface != 0) ? g_window : nullptr;
        OH_LOG_INFO(LOG_APP, "probe_run_window start: %{public}s useSurface=%{public}d", path, useSurface);
        std::string p(path);
        int t = timeout;
        std::thread([p, t, w]() {
            int r = g_runWindow(p.c_str(), t, w);
            OH_LOG_INFO(LOG_APP, "probe_run_window done: %{public}d", r);
        }).detach();
        result = 0; // 已启动（结果经 lastReport 取）
    } else {
        OH_LOG_ERROR(LOG_APP, "runWindow unavailable: fn=%{public}p", (void*)g_runWindow);
    }
    napi_value ret = nullptr;
    napi_create_int32(env, result, &ret);
    return ret;
}

static napi_value LastReport(napi_env env, napi_callback_info info)
{
    EnsureLoaded();
    const char* report = (g_report != nullptr) ? g_report() : "";
    napi_value ret = nullptr;
    napi_create_string_utf8(env, report ? report : "", NAPI_AUTO_LENGTH, &ret);
    return ret;
}

using FramePtrFn = const void* (*)();
using FrameIntFn = int (*)();
using FrameSeqFn = long long (*)();
static FramePtrFn g_framePtr = nullptr;
static FrameIntFn g_frameW = nullptr;
static FrameIntFn g_frameH = nullptr;
static FrameSeqFn g_frameSeq = nullptr;

static void EnsureFrameLoaded()
{
    EnsureLoaded();
    if (g_handle == nullptr || g_framePtr != nullptr) return;
    g_framePtr = reinterpret_cast<FramePtrFn>(dlsym(g_handle, "probe_frame_ptr"));
    g_frameW = reinterpret_cast<FrameIntFn>(dlsym(g_handle, "probe_frame_w"));
    g_frameH = reinterpret_cast<FrameIntFn>(dlsym(g_handle, "probe_frame_h"));
    g_frameSeq = reinterpret_cast<FrameSeqFn>(dlsym(g_handle, "probe_frame_seq"));
}

// frame() -> {buf: external ArrayBuffer, w, h, seq} 或 null（无帧）。
static napi_value Frame(napi_env env, napi_callback_info info)
{
    EnsureFrameLoaded();
    if (g_framePtr == nullptr || g_frameW == nullptr || g_frameH == nullptr || g_frameSeq == nullptr) {
        napi_value nullv = nullptr; napi_get_null(env, &nullv); return nullv;
    }
    const void* ptr = g_framePtr();
    int w = g_frameW(), h = g_frameH();
    long long seq = g_frameSeq();
    if (ptr == nullptr || w <= 0 || h <= 0 || seq <= 0) {
        napi_value nullv = nullptr; napi_get_null(env, &nullv); return nullv;
    }
    napi_value obj = nullptr; napi_create_object(env, &obj);
    napi_value buf = nullptr;
    size_t bytes = (size_t)w * h * 4;
    napi_status st = napi_create_external_arraybuffer(env, const_cast<void*>(ptr), bytes, nullptr, nullptr, &buf);
    if (st != napi_ok || buf == nullptr) {
        // external 不被接受时回退：普通 ArrayBuffer + 拷贝。
        OH_LOG_WARN(LOG_APP, "external arraybuffer failed st=%{public}d, fallback copy", (int)st);
        void* data = nullptr;
        st = napi_create_arraybuffer(env, bytes, &data, &buf);
        if (st != napi_ok || buf == nullptr || data == nullptr) {
            napi_value nullv = nullptr; napi_get_null(env, &nullv); return nullv;
        }
        memcpy(data, ptr, bytes);
    }
    napi_set_named_property(env, obj, "buf", buf);
    napi_value vw = nullptr; napi_create_int32(env, w, &vw); napi_set_named_property(env, obj, "w", vw);
    napi_value vh = nullptr; napi_create_int32(env, h, &vh); napi_set_named_property(env, obj, "h", vh);
    napi_value vs = nullptr; napi_create_int64(env, seq, &vs); napi_set_named_property(env, obj, "seq", vs);
    return obj;
}

EXTERN_C_START
static napi_value Init(napi_env env, napi_value exports)
{
    napi_property_descriptor desc[] = {
        { "run", nullptr, Run, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "attach", nullptr, Attach, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "runWindow", nullptr, RunWindow, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "lastReport", nullptr, LastReport, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "platform", nullptr, Platform, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "caps", nullptr, Caps, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "capsDump", nullptr, CapsDump, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "gpuProbe", nullptr, GpuProbe, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "vulkanSurface", nullptr, VulkanSurface, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "frame", nullptr, Frame, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "lastError", nullptr, LastError, nullptr, nullptr, nullptr, napi_default, nullptr },
    };
    napi_define_properties(env, exports, sizeof(desc) / sizeof(desc[0]), desc);
    return exports;
}
EXTERN_C_END

static napi_module probeModule = {
    .nm_version = 1,
    .nm_flags = 0,
    .nm_filename = nullptr,
    .nm_register_func = Init,
    .nm_modname = "ohosprobe",
    .nm_priv = ((void*)0),
    .reserved = { 0 },
};

extern "C" __attribute__((constructor)) void RegisterOhosProbeModule(void)
{
    napi_module_register(&probeModule);
}

