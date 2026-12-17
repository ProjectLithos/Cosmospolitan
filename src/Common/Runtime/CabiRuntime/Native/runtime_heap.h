/* BSD-3-Clause. Application-local, non-moving, explicitly rooted heap. */
#ifndef COSMOS_CABI_RUNTIME_HEAP_H
#define COSMOS_CABI_RUNTIME_HEAP_H
#include <stddef.h>
#include <stdint.h>
#include "cabi_numbers.h"
#define CABI_HEAP_ALIGNMENT 16u
#define CABI_HEAP_MIN_BYTES 48u
/* One executing thread only; caller must exclude collection during mutation.
 * Object references occupy a prefix of pointer-sized slots. These are NOT
 * NativeAOT object layouts. An eventual GC adapter must supply exact roots
 * and actual compiler layout descriptors before using this for managed code. */
typedef struct { unsigned char *base; size_t bytes; } cabi_heap;
typedef struct { size_t live_objects, live_bytes, free_bytes, largest_free; } cabi_heap_stats;
int64_t cabi_heap_init(cabi_heap *heap, void *arena, size_t bytes);
int64_t cabi_heap_allocate(cabi_heap *heap, size_t bytes, uint32_t references, void **result);
int64_t cabi_heap_set_reference(cabi_heap *heap, void *object, uint32_t slot, void *target);
int64_t cabi_heap_collect(cabi_heap *heap, void *const *roots, size_t root_count);
int64_t cabi_heap_statistics(const cabi_heap *heap, cabi_heap_stats *result);
/* Checked base + count * element, without truncating to uint32_t. */
int64_t cabi_runtime_object_size(size_t base, size_t count, size_t element, size_t *result);
#endif
