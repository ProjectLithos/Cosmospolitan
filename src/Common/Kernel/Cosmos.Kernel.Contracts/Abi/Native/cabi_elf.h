/* Cosmospolitan CABI static executable loader, BSD-3-Clause. */
#ifndef CABI_ELF_H
#define CABI_ELF_H
#include "cabi.h"
#define CABI_ELF_MAX_LOAD 32u
#define CABI_ELF_MAX_PHDR 128u
#define CABI_ELF_R 4u
#define CABI_ELF_W 2u
#define CABI_ELF_X 1u

typedef struct {
    uint64_t user_min, user_end, available_features, max_image_bytes;
    uint32_t architecture, page_shift;
} cabi_elf_policy;
typedef struct {
    uint64_t address, file_offset, file_bytes, memory_bytes, page_start, page_bytes;
    uint32_t flags;
} cabi_elf_segment;
typedef struct {
    uint64_t entry, required_features, mapped_bytes;
    uint32_t count;
    cabi_elf_segment segments[CABI_ELF_MAX_LOAD];
} cabi_elf_plan;
/* image is a trusted immutable snapshot of a single opened executable.
 * No allocation, callbacks, or user-memory access during validation.
 * Output is unchanged on failure. */
int64_t cabi_elf_validate(const uint8_t *image, size_t size,
    const cabi_elf_policy *policy, cabi_elf_plan *out);
/* Trusted backend owns an unpublished process. Map must return a supervisor
 * alias with write access, not an unchecked user pointer. The user mapping
 * must not be runnable until commit. Rollback destroys ALL state, including
 * a failed partially completed map/commit. No callbacks on invalid ELF. */
typedef struct {
    void *context;
    int64_t (*begin)(void *);
    int64_t (*map)(void *, uint64_t address, size_t size, uint8_t **alias);
    int64_t (*protect)(void *, uint64_t address, size_t size, uint32_t flags);
    int64_t (*commit)(void *, const cabi_elf_plan *);
    void (*rollback)(void *);
} cabi_elf_backend;
int64_t cabi_elf_load(const uint8_t *image, size_t size,
    const cabi_elf_policy *policy, const cabi_elf_backend *backend);
#endif
