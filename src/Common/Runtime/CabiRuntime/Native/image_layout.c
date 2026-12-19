/* BSD-3-Clause. Binding for the already validated static application ELF.
 * The fixed stack layout is the current CABI development profile, not a promise
 * that arbitrary future loaders use the same addresses. */
#include "image_layout.h"
#include "cabi_image.h"
extern const uint8_t __ehdr_start[];
extern const uintptr_t __Modules_start[],__Modules_end[];
extern uint8_t __eh_frame_start[],__eh_frame_end[];
extern uint8_t __dotnet_eh_table_start[],__dotnet_eh_table_end[];
extern uintptr_t cabi_runtime_entry_stack_top;
static cabi_runtime_range image[CABI_RUNTIME_MAX_RANGES];
static uint32_t image_count;
static uint64_t stack_low,stack_high;
static uint8_t *module_name;
static int32_t module_name_length;
/* Use the loader-provided image identity, not a fabricated host path. */
static int capture_module_name(const cabi_startup *s) {
    const uintptr_t low = CABI_IMAGE_STARTUP, high = CABI_IMAGE_END;
    if (!s->argc || s->argv < low + sizeof(*s) || s->argv > high - sizeof(uint64_t) || (s->argv & 7u)) return 0;
    uintptr_t at = *(const uint64_t *)(uintptr_t)s->argv;
    if (at < low + sizeof(*s) || at >= high) return 0;
    uint8_t *name = (uint8_t *)at;
    size_t length = 0;
    while (length < high - at && name[length]) ++length;
    if (!length || length == high - at) return 0;
    module_name = name;
    module_name_length = (int32_t)length;
    return 1;
}
int32_t RhGetModuleFileName(void *address, uint8_t **name) {
    *name = NULL;
    if (!module_name || !cabi_runtime_image_contains((uintptr_t)address, 1, CABI_RUNTIME_IMAGE_R)) return 0;
    *name = module_name;
    return module_name_length;
}
/* ILC emits the same split startup and runtime export used by the kernel. */
extern void *RhpRegisterOsModule(void *image_base);
extern void __managed__Startup(void);
extern int32_t cabi_managed_runtime_ready(void);
extern void cabi_managed_shutdown(void);
uint32_t cabi_runtime_image_ranges(cabi_runtime_range *out,uint32_t cap) {
    if (!out || !image_count || cap<image_count) return 0;
    for (uint32_t i=0;i<image_count;++i) out[i]=image[i];
    return image_count;
}
uint32_t cabi_runtime_image_contains(uint64_t at,uint64_t bytes,uint32_t access) {
    return (uint32_t)cabi_runtime_range_contains(image,image_count,at,bytes,access);
}
uint64_t cabi_runtime_image_base(void) { return image_count?(uintptr_t)__ehdr_start:0; }
uint32_t cabi_runtime_modules(void **table) {
    if (!table) return 0;
    *table=NULL;
    uintptr_t start=(uintptr_t)__Modules_start,end=(uintptr_t)__Modules_end;
    if (!image_count || end<=start || (start&7u) || (end-start)%8u ||
        (end-start)/8u>CABI_RUNTIME_MAX_MODULES ||
        !cabi_runtime_image_contains(start,end-start,CABI_RUNTIME_IMAGE_R)) return 0;
    *table=(void *)start;
    return (uint32_t)((end-start)/8u);
}
uint32_t cabi_runtime_stack_bounds(uint64_t *low,uint64_t *high) {
    if (!low || !high || !stack_low || stack_high<=stack_low) return 0;
    *low=stack_low; *high=stack_high; return 1;
}
void *cabi_runtime_eh_start(void) { return image_count?__eh_frame_start:NULL; }
void *cabi_runtime_eh_end(void) { return image_count?__eh_frame_end:NULL; }
static int check_range(const uint8_t *first,const uint8_t *last) {
    uintptr_t a=(uintptr_t)first,b=(uintptr_t)last;
    return b>a && cabi_runtime_image_contains(a,b-a,CABI_RUNTIME_IMAGE_R);
}
int32_t cabi_runtime_initialize(const cabi_startup *s,cabi_managed_trap trap,uint32_t arch) {
    /* This kit is deliberately only x64/single managed thread. No privileged
     * transitions, no Linux CRT, and no guessed stack interval. The first page
     * of the static image contains the ELF/program headers in this link profile. */
    if (!s || !trap || arch!=CABI_ARCH_X64 || s->page_size!=CABI_IMAGE_PAGE) return CABI_APP_EXIT_LAYOUT_ARGUMENTS;
    if ((uintptr_t)s!=CABI_IMAGE_STARTUP) return CABI_APP_EXIT_STARTUP_ADDRESS;
    if (cabi_runtime_entry_stack_top!=CABI_IMAGE_STACK_TOP) return CABI_APP_EXIT_STACK_TOP;
    image_count=cabi_runtime_decode_ranges(__ehdr_start,CABI_IMAGE_PAGE,arch,image,CABI_RUNTIME_MAX_RANGES);
    if (!image_count) return CABI_APP_EXIT_IMAGE_RANGES;
    if (!cabi_runtime_image_contains((uintptr_t)__ehdr_start,64,CABI_RUNTIME_IMAGE_R)) { image_count=0; return CABI_APP_EXIT_IMAGE_HEADER; }
    void *table=NULL;
    if (!cabi_runtime_modules(&table)) { image_count=0; return CABI_APP_EXIT_MODULE_TABLE; }
    if (!check_range(__eh_frame_start,__eh_frame_end)) { image_count=0; return CABI_APP_EXIT_EH_FRAME; }
    if (!check_range(__dotnet_eh_table_start,__dotnet_eh_table_end)) { image_count=0; return CABI_APP_EXIT_DOTNET_EH; }
    if (!capture_module_name(s)) { image_count=0; return CABI_APP_EXIT_MODULE_NAME; }
    stack_high=cabi_runtime_entry_stack_top;
    stack_low=stack_high-CABI_IMAGE_STACK_PAGES*CABI_IMAGE_PAGE;
    if (RhpRegisterOsModule((void *)__ehdr_start)!=(void *)__ehdr_start) { image_count=0; stack_low=stack_high=0; return CABI_APP_EXIT_REGISTER_MODULE; }
    __managed__Startup();
    if (cabi_managed_runtime_ready()==1) return 0;
    image_count=0; stack_low=stack_high=0; return CABI_APP_EXIT_NOT_READY;
}
void cabi_runtime_shutdown(void) {
    cabi_managed_shutdown();
    stack_low=stack_high=0; image_count=0; module_name=NULL; module_name_length=0;
}
