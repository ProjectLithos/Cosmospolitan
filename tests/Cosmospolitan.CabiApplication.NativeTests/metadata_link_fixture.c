/* TEST ONLY: metadata/link layout; never admit or execute this image. */
#include "image_layout.h"
#include <stdint.h>
struct rtr_header { uint32_t signature; uint16_t major,minor; uint32_t flags; uint16_t count; uint8_t size,type; };
static const struct rtr_header hdr={0x525452,16,0,0,0,24,1};
__attribute__((section(".modules"),used)) static const void * const mod=&hdr;
__attribute__((section(".dotnet_eh_table"),used)) static const uint8_t eh[8]={1};
void *RhpRegisterOsModule(void *p){return p;}
void __managed__Startup(void){}
int32_t cabi_managed_runtime_ready(void){return 0;}
void cabi_managed_shutdown(void){}
int32_t cosmospolitan_application_main(const cabi_startup *s,cabi_managed_trap t,uint32_t a) { (void)s;(void)t;(void)a;return 125; }
/* Resolve the existing native EH assembly for a link test only. */
static uintptr_t exinfo;
uintptr_t *__cosmos_exinfo_head(void) { return &exinfo; }
_Noreturn void RhThrowEx(void) { __builtin_trap(); }

/* Only fixture data and callbacks: production symbols must come from the real objects. */
struct { uint32_t count; const char *entries[2]; } g_compilerEmbeddedKnobsBlob={1,{"fixture-key","fixture-value"}};
_Noreturn void RhpCidResolve(void) { __builtin_trap(); }
