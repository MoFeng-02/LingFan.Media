// ohos_seccompfix.c — HarmonyOS app-sandbox seccomp workaround for the .NET runtime.
// Source: AwAUI/AwAUI src/Mobile/AwAUI.HarmonyOS/build/ohos_seccompfix.c (MIT License, Copyright (c) 2026 AwAUI).
//
// HarmonyOS real devices (unlike the API 26 emulator) enforce the app seccomp
// whitelist: syscalls outside the whitelist raise SIGSYS and kill the process.
// The stock linux-musl .NET runtime probes NUMA support via get_mempolicy at GC
// startup — not whitelisted — so any NativeAOT app dies instantly on launch
// (signo 31, si_code 1/SYS_SECCOMP on the main thread). The same policy kills
// rseq, clone3 and close_range, which musl and the runtime otherwise fall back
// from gracefully.
//
// Upstream fixed this for OpenHarmony targets (dotnet/runtime #134670) by
// compiling the NUMA paths out, but stock linux-musl builds carry no such
// treatment. Instead this file interposes the libc syscall() symbol at static
// link time: linked into the final shared library as a plain object input, its
// definition wins over the dynamic libc.so for every internal caller. Blocked
// syscalls are emulated as ENOSYS — the exact "not supported" contract musl and
// the .NET runtime already implement fallbacks for (NUMA disabled, rseq/clone3/
// close_range alternate paths). Everything else is forwarded with a raw svc.
//
// Syscall numbers come from the target headers (asm-generic for aarch64, the
// x86_64 table for x64), so the same source serves both ABIs.

#include <stdarg.h>
#include <errno.h>
#include <sys/syscall.h>

// The numbers exist in every musl/glibc sysroot, but guard anyway so a missing
// macro degrades to "not blocked" instead of a compile error.
static int ohos_seccomp_blocked(long n)
{
#ifdef SYS_mbind
    if (n == SYS_mbind) return 1;
#endif
#ifdef SYS_get_mempolicy
    if (n == SYS_get_mempolicy) return 1;
#endif
#ifdef SYS_set_mempolicy
    if (n == SYS_set_mempolicy) return 1;
#endif
#ifdef SYS_rseq
    if (n == SYS_rseq) return 1;
#endif
#ifdef SYS_clone3
    if (n == SYS_clone3) return 1;
#endif
#ifdef SYS_close_range
    if (n == SYS_close_range) return 1;
#endif
    return 0;
}

#if defined(__aarch64__)
static long ohos_raw_syscall6(long n, long a, long b, long c, long d, long e, long f)
{
    register long x0 __asm__("x0") = a;
    register long x1 __asm__("x1") = b;
    register long x2 __asm__("x2") = c;
    register long x3 __asm__("x3") = d;
    register long x4 __asm__("x4") = e;
    register long x5 __asm__("x5") = f;
    register long x8 __asm__("x8") = n;
    __asm__ volatile(
        "svc #0"
        : "+r"(x0)
        : "r"(x1), "r"(x2), "r"(x3), "r"(x4), "r"(x5), "r"(x8)
        : "memory", "cc");
    return x0;
}
#elif defined(__x86_64__)
static long ohos_raw_syscall6(long n, long a, long b, long c, long d, long e, long f)
{
    long ret;
    register long r10 __asm__("r10") = d;
    register long r8 __asm__("r8") = e;
    register long r9 __asm__("r9") = f;
    __asm__ volatile(
        "syscall"
        : "=a"(ret)
        : "a"(n), "D"(a), "S"(b), "d"(c), "r"(r10), "r"(r8), "r"(r9)
        : "rcx", "r11", "memory", "cc");
    return ret;
}
#else
#error "ohos_seccompfix: unsupported architecture"
#endif

// Interposed libc syscall(). Must replicate musl's contract: invoke the kernel,
// translate negative in-range results to errno + return -1.
long syscall(long n, ...)
{
    va_list ap;
    va_start(ap, n);
    long a = va_arg(ap, long);
    long b = va_arg(ap, long);
    long c = va_arg(ap, long);
    long d = va_arg(ap, long);
    long e = va_arg(ap, long);
    long f = va_arg(ap, long);
    va_end(ap);

    if (ohos_seccomp_blocked(n)) {
        errno = ENOSYS;
        return -1;
    }

    long ret = ohos_raw_syscall6(n, a, b, c, d, e, f);
    if (ret < 0 && ret >= -4095) {
        errno = (int)-ret;
        return -1;
    }
    return ret;
}
