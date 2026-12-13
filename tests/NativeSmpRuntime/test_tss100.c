#include <stdio.h>
int cosmos_tss100_host_test(void);
int main(void) { int result=cosmos_tss100_host_test(); if(result) { printf("TSS host test FAIL %d\n",result); return result; } puts("TSS descriptor/stack host tests PASS"); return 0; }
