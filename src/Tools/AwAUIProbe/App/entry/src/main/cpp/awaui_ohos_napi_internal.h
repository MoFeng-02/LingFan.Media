#ifndef AWAUI_OHOS_NAPI_INTERNAL_H
#define AWAUI_OHOS_NAPI_INTERNAL_H

#include <cstdint>
#include <napi/native_api.h>
#include <uv.h>

extern "C" {

typedef void (*AwAUIWakeupFn)();

// 应用入口（由 Native/AppEntry.cs 导出）
int32_t awaui_ohos_app_init(
    int32_t width,
    int32_t height,
    double density,
    AwAUIWakeupFn wakeupCallback);

// AwAUI.HarmonyOS 内置 C ABI 导出函数
void awaui_ohos_surface_created(void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_changed(int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_destroyed();
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_touch(int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_mouse(int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_key(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
void awaui_ohos_device_type(int32_t deviceType);
void awaui_ohos_config_changed(uint8_t prefersDark, double fontScale, uint8_t prefersReducedMotion, uint8_t highContrast);
uint8_t awaui_ohos_back_pressed();

} // extern "C"

namespace awaui_ohos {

extern double g_density;
extern bool g_initialized;
extern uv_async_t g_wakeupAsync;
extern bool g_wakeupReady;

void EnsureWakeupInitialized(napi_env env);
void RequestMainLoopWakeup();
void ReplayPendingHostState();

napi_value SetDensity(napi_env env, napi_callback_info info);
napi_value NotifyDeviceType(napi_env env, napi_callback_info info);
napi_value NotifyConfigChanged(napi_env env, napi_callback_info info);
napi_value NotifySafeArea(napi_env env, napi_callback_info info);
napi_value NotifyLifecycle(napi_env env, napi_callback_info info);
napi_value NotifyMemoryLevel(napi_env env, napi_callback_info info);
napi_value HandleBackPress(napi_env env, napi_callback_info info);
napi_value DrainDispatcher(napi_env env, napi_callback_info info);

} // namespace awaui_ohos

#endif // AWAUI_OHOS_NAPI_INTERNAL_H
