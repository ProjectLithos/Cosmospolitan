/* Inactive application image bridge. BSD-3-Clause. */
#ifndef CABI_IMAGE_H
#define CABI_IMAGE_H
#include "cabi_elf.h"
#include "cabi_startup.h"
#define CABI_IMAGE_PAGE 4096u
#define CABI_IMAGE_STACK_PAGES 16u
#define CABI_IMAGE_MAX_PAGES 1024u
#define CABI_IMAGE_WORDS (8u+7u*CABI_ELF_MAX_LOAD)
/* The final 128 KiB of lower canonical space is reserved for initial stack,
 * guard and startup. The executable may not overlap that reservation. */
#define CABI_IMAGE_END UINT64_C(0x800000000000)
#define CABI_IMAGE_RESERVED (CABI_IMAGE_END-UINT64_C(0x20000))
#define CABI_IMAGE_STACK_TOP (CABI_IMAGE_RESERVED+UINT64_C(0x11000))
#define CABI_IMAGE_STARTUP (CABI_IMAGE_END-UINT64_C(0x1000))
/* Internal native/managed interface, not application ABI. Diagnostic profile
 * only: accepts bootstrap/console-write requirements for image preparation,
 * but advertises no live capabilities. argv[0] only; zero inherited handles.
 * All output pointers designate distinct trusted kernel buffers. */
int64_t cabi_prepare_image(const uint8_t *image,size_t size,const uint8_t *name,
    size_t name_size,uint32_t arch,uint64_t *words,size_t word_count,
    uint8_t *startup,size_t startup_capacity);
/* Staging requirements, not live kernel capability flags. */
#define CABI_IMAGE_SHELL_FEATURES (CABI_FEATURE_BOOTSTRAP | CABI_FEATURE_CONSOLE_WRITE | \
    CABI_FEATURE_CONSOLE_STYLE | CABI_FEATURE_PROCESS_SPAWN_WAIT | CABI_FEATURE_CONSOLE_READ)
int64_t cabi_prepare_shell_image(const uint8_t *image,size_t size,uint32_t arch,
    uint64_t *words,size_t word_count,uint8_t *startup,size_t startup_capacity);
/* Managed application staging is a separate, opt-in development profile. */
#define CABI_IMAGE_MANAGED_FEATURES (CABI_FEATURE_BOOTSTRAP | CABI_FEATURE_CONSOLE_WRITE | CABI_FEATURE_MANAGED_RUNTIME)
int64_t cabi_prepare_managed_image(const uint8_t *image,size_t size,uint32_t arch,
    uint64_t *words,size_t word_count,uint8_t *startup,size_t startup_capacity);
int64_t cabi_find_managed_trap(const uint8_t *image,size_t size,uint64_t *trap);
#endif
