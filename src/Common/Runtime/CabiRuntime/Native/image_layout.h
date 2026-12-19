/* BSD-3-Clause. Process image metadata; no kernel addresses or kernel imports. */
#ifndef COSMOS_CABI_RUNTIME_IMAGE_LAYOUT_H
#define COSMOS_CABI_RUNTIME_IMAGE_LAYOUT_H
#include "runtime_services.h"
#define CABI_RUNTIME_IMAGE_R 1u
#define CABI_RUNTIME_IMAGE_W 2u
#define CABI_RUNTIME_IMAGE_X 4u
#define CABI_RUNTIME_MAX_RANGES 32u
#define CABI_RUNTIME_MAX_MODULES 256u
/* Pure ELF-header decoder. Input covers the ELF header and program header table,
 * not necessarily the whole file. The kernel has already validated/mapped the ELF.
 * Do not use this as an untrusted executable admission check. */
typedef struct { uint64_t start, bytes, access; } cabi_runtime_range;
uint32_t cabi_runtime_decode_ranges(const void *header,size_t header_bytes,
    uint32_t arch,cabi_runtime_range *out,uint32_t capacity);
int cabi_runtime_range_contains(const cabi_runtime_range *ranges,uint32_t count,
    uint64_t address,uint64_t bytes,uint32_t access);
/* Actual linked application, available only after runtime startup validates it. */
uint32_t cabi_runtime_image_ranges(cabi_runtime_range *out,uint32_t capacity);
uint32_t cabi_runtime_image_contains(uint64_t address,uint64_t bytes,uint32_t access);
uint32_t cabi_runtime_modules(void **table);
uint64_t cabi_runtime_image_base(void);
uint32_t cabi_runtime_stack_bounds(uint64_t *low,uint64_t *high);
void *cabi_runtime_eh_start(void);
void *cabi_runtime_eh_end(void);
#endif
