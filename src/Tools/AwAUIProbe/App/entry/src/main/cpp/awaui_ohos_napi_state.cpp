#include "awaui_ohos_napi_internal.h"

namespace awaui_ohos {

namespace {
double g_safeLeft = 0, g_safeTop = 0, g_safeRight = 0, g_safeBottom = 0, g_safeKeyboard = 0;
bool g_hasSafeArea = false;
int32_t g_deviceType = 0;
bool g_hasDeviceType = false;
uint8_t g_prefersDark = 0;
double g_fontScale = 1.0;
bool g_hasConfig = false;
}

void ReplayPendingHostState() {
    if (g_hasDeviceType) {
        awaui_ohos_device_type(g_deviceType);
    }
    if (g_hasConfig) {
        awaui_ohos_config_changed(g_prefersDark, g_fontScale, 0, 0);
    }
    if (g_hasSafeArea) {
        awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
    }
}

napi_value SetDensity(napi_env env, napi_callback_info info) {
    EnsureWakeupInitialized(env);
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    double density = 3.0;
    if (argc >= 1 && napi_get_value_double(env, args[0], &density) == napi_ok && density > 0.0) {
        g_density = density;
    }
    return nullptr;
}

napi_value NotifyDeviceType(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t deviceType = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &deviceType) == napi_ok) {
        g_deviceType = deviceType;
        g_hasDeviceType = true;
        if (g_initialized) {
            awaui_ohos_device_type(deviceType);
        }
    }
    return nullptr;
}

napi_value NotifyConfigChanged(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool prefersDark = false;
    double fontScale = 1.0;
    if (argc >= 1) napi_get_value_bool(env, args[0], &prefersDark);
    if (argc >= 2) napi_get_value_double(env, args[1], &fontScale);
    g_prefersDark = prefersDark ? 1 : 0;
    g_fontScale = fontScale > 0.0 ? fontScale : 1.0;
    g_hasConfig = true;
    if (g_initialized) {
        awaui_ohos_config_changed(g_prefersDark, g_fontScale, 0, 0);
    }
    return nullptr;
}

napi_value NotifySafeArea(napi_env env, napi_callback_info info) {
    size_t argc = 5;
    napi_value args[5];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 4) {
        napi_get_value_double(env, args[0], &g_safeLeft);
        napi_get_value_double(env, args[1], &g_safeTop);
        napi_get_value_double(env, args[2], &g_safeRight);
        napi_get_value_double(env, args[3], &g_safeBottom);
        if (argc >= 5) napi_get_value_double(env, args[4], &g_safeKeyboard);
        g_hasSafeArea = true;
        if (g_initialized) {
            awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
        }
    }
    return nullptr;
}

napi_value NotifyLifecycle(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t state = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &state) == napi_ok && g_initialized) {
        awaui_ohos_lifecycle(state);
    }
    return nullptr;
}

napi_value NotifyMemoryLevel(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t level = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &level) == napi_ok && g_initialized) {
        awaui_ohos_memory_pressure(level);
    }
    return nullptr;
}

napi_value HandleBackPress(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, g_initialized && awaui_ohos_back_pressed() != 0, &result);
    return result;
}

napi_value DrainDispatcher(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_create_int32(env, g_initialized ? awaui_ohos_drain_dispatcher() : 0, &result);
    return result;
}

} // namespace awaui_ohos
