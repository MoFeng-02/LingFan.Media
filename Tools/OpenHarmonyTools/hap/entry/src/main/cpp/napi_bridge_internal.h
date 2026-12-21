#ifndef OHOSDECODEPROBE_NAPI_INTERNAL_H
#define OHOSDECODEPROBE_NAPI_INTERNAL_H

#include <napi/native_api.h>

extern void* g_handle;
extern const char* g_error;
extern void* g_window;

void EnsureLoaded();

napi_value Platform(napi_env env, napi_callback_info info);
napi_value Caps(napi_env env, napi_callback_info info);
napi_value CapsDump(napi_env env, napi_callback_info info);
napi_value GpuProbe(napi_env env, napi_callback_info info);
napi_value VulkanSurface(napi_env env, napi_callback_info info);
napi_value LastError(napi_env env, napi_callback_info info);

#endif // OHOSDECODEPROBE_NAPI_INTERNAL_H
