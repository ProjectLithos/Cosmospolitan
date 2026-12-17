/* CABI 1.0 Draft 1: public fixed-width records. No kernel implementation details. */
#ifndef COSMOPOLITAN_CABI_H
#define COSMOPOLITAN_CABI_H
#include <stdint.h>
#include <stddef.h>
#include "cabi_numbers.h"
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__
#error CABI requires a little-endian target
#endif

typedef struct {
    uint32_t size;
    uint16_t major, minor;
    uint32_t architecture, page_shift;
    uint64_t features, user_min, user_end;
} cabi_info;

typedef struct {
    uint32_t size;
    uint16_t major, minor;
    uint32_t argc, envc;
    uint64_t argv, envp, stdin_handle, stdout_handle, stderr_handle;
    uint64_t parent_endpoint, page_size, reserved;
} cabi_startup;

typedef struct {
    uint32_t size, foreground, background, flags;
} cabi_console_style;

/* Draft ConsoleEditing profile, fixed-width and independent of scan codes. */
typedef struct { uint32_t key, character; } cabi_console_key;
typedef struct { uint32_t size, cols, rows, left, top, flags; } cabi_console_cursor;
#define CABI_CONSOLE_KEY_MAX 11u
#define CABI_CONSOLE_EDIT_MAX 5u
_Static_assert(sizeof(cabi_console_key)==8 && offsetof(cabi_console_key,character)==4, "ConsoleKey layout");
_Static_assert(sizeof(cabi_console_cursor)==24 && offsetof(cabi_console_cursor,flags)==20, "ConsoleCursor layout");

typedef struct {
    uint32_t size;
    uint16_t major, minor;
    uint64_t required_features;
    uint32_t runtime_profile, flags;
} cabi_elf_note;

_Static_assert(sizeof(cabi_info) == 40 && _Alignof(cabi_info) == 8, "AbiInfo layout");
_Static_assert(offsetof(cabi_info, features) == 16 && offsetof(cabi_info, user_end) == 32, "AbiInfo offsets");
_Static_assert(sizeof(cabi_startup) == 80 && _Alignof(cabi_startup) == 8, "StartupInfo layout");
_Static_assert(offsetof(cabi_startup, argv) == 16 && offsetof(cabi_startup, stdin_handle) == 32 && offsetof(cabi_startup, parent_endpoint) == 56 && offsetof(cabi_startup, reserved) == 72, "StartupInfo offsets");
_Static_assert(sizeof(cabi_console_style) == 16 && _Alignof(cabi_console_style) == 4, "ConsoleStyle layout");
_Static_assert(sizeof(cabi_elf_note) == 24 && offsetof(cabi_elf_note, required_features) == 8, "ELF note layout");

/* User-space trap stubs. Ordinary calls use the platform C ABI. */
static inline int64_t cabi_call(uint32_t number, uint64_t a0, uint64_t a1, uint64_t a2, uint64_t a3, uint64_t a4, uint64_t a5) {
#if defined(__x86_64__)
    register uint64_t rax __asm__("rax") = number;
    register uint64_t r10 __asm__("r10") = a3;
    register uint64_t r8 __asm__("r8") = a4;
    register uint64_t r9 __asm__("r9") = a5;
    __asm__ volatile("syscall" : "+a"(rax) : "D"(a0), "S"(a1), "d"(a2), "r"(r10), "r"(r8), "r"(r9) : "rcx", "r11", "cc", "memory");
    return (int64_t)rax;
#elif defined(__aarch64__)
    register uint64_t x0 __asm__("x0") = a0;
    register uint64_t x1 __asm__("x1") = a1;
    register uint64_t x2 __asm__("x2") = a2;
    register uint64_t x3 __asm__("x3") = a3;
    register uint64_t x4 __asm__("x4") = a4;
    register uint64_t x5 __asm__("x5") = a5;
    register uint64_t x8 __asm__("x8") = number;
    __asm__ volatile("svc #0" : "+r"(x0) : "r"(x1), "r"(x2), "r"(x3), "r"(x4), "r"(x5), "r"(x8) : "cc", "memory");
    return (int64_t)x0;
#else
#error Unsupported CABI architecture
#endif
}
#endif
