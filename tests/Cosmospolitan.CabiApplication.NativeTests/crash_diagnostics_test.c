#include <assert.h>
#include <stdint.h>
#include <string.h>
#include <stdio.h>
uint8_t *RhGetRuntimeVersion(int32_t *);
uint8_t *RhGetCrashInfoBuffer(int32_t *);
void RhCreateCrashDumpIfEnabled(void *);
static char output[40000]; static size_t used;
int64_t cabi_runtime_write(const uint8_t *p,uint32_t n,uint32_t error) { assert(error==1); assert(used+n<sizeof output); memcpy(output+used,p,n); used+=n; return 0; }
int main(void) { int32_t n; uint8_t *v=RhGetRuntimeVersion(&n); assert(n==(int32_t)strlen((char*)v)); uint8_t *b=RhGetCrashInfoBuffer(&n); assert(n==8192); memcpy(b,"abc\001",5); RhCreateCrashDumpIfEnabled(0); assert(strstr(output,"abc\\x01")); memset(b,255,n); used=0; RhCreateCrashDumpIfEnabled(0); assert(used>32768); puts("crash diagnostic test PASS"); }
