/* Independent CABI bootstrap shell. BSD-3-Clause. */
#ifndef COSMOS_BOOTSTRAP_SHELL_H
#define COSMOS_BOOTSTRAP_SHELL_H
#include "cabi_process.h"
#define SHELL_LINE_BYTES 512u
#define SHELL_HISTORY_COUNT 16u
#define SHELL_REQUIRED (CABI_FEATURE_BOOTSTRAP | CABI_FEATURE_CONSOLE_WRITE | CABI_FEATURE_CONSOLE_STYLE | CABI_FEATURE_PROCESS_SPAWN_WAIT | CABI_FEATURE_CONSOLE_READ)
typedef int64_t (*shell_trap)(void *,uint32_t,const uint64_t[6]);
typedef struct {
    shell_trap call;
    void *context;
    uint64_t input,output,error;
    char history[SHELL_HISTORY_COUNT][SHELL_LINE_BYTES];
    unsigned history_next,history_count;
    int skip_lf;
    int32_t last_exit;
} shell_session;
/* Pure parser, bounded packet, no allocations or shell expansion. */
int64_t shell_parse(const char *line,size_t length,cabi_spawn_header *header,uint8_t *args,size_t capacity);
/* Run the actual shell logic against the selected trap transport. */
int32_t shell_run(shell_session *session);
#endif
