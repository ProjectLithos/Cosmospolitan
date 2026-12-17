/* Opt-in, bounded hardware diagnostic; not a general user-mode scheduler. BSD-3-Clause. */
#ifndef COSMOS_CABI_X64_PROBE_H
#define COSMOS_CABI_X64_PROBE_H
#include "cabi_x64_entry.h"
#define CABI_PROBE_BASE UINT64_C(0x400000000000)
#define CABI_PROBE_STACK UINT64_C(0x7fffffff1000)
#define CABI_PROBE_START UINT64_C(0x7ffffffff000)
#define CABI_PROBE_ANCHOR_PAGES 8u
#define CABI_PROBE_PAGES 11u
#define CABI_PROBE_MASK UINT64_C(0x000ffffffffff000)
/* These offsets are the instruction after SYSCALL in the fixed fixture. */
#define CABI_PROBE_LENGTH 58u
#define CABI_CONSOLE_LENGTH 165u
#define CABI_CONSOLE_PHASE 16u
#define CABI_INPUT_PHASE 32u
#define CABI_INPUT_LENGTH 261u
#define CABI_PROCESS_PHASE 48u
#define CABI_PROCESS_LENGTH 234u
int cabi_process_code_valid(const uint8_t *code,size_t size);
int cabi_process_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
int cabi_input_code_valid(const uint8_t *code,size_t size);
int cabi_input_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
int cabi_console_code_valid(const uint8_t *code,size_t size);
int cabi_console_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
/* Hardware result 1=captured, 2=user fault; 20..29=refused before activation.
 * 30..36 give descriptor/TSS-specific preflight failures;
 * 37..42 identify fixture or shadow-root refusal.
 * The three phases are bounded integer-only code. No untrusted program is run. */
int cabi_probe_code_valid(const uint8_t *code,size_t size);
int cabi_probe_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
/* Zero means valid; 31/32=selector/descriptor mismatch, 33=no usable
 * busy TSS, 34=invalid TSS address. No privileged instruction is executed. */
unsigned cabi_probe_descriptor_status(const uint8_t *gdt,uint16_t limit,
    uint16_t cs,uint16_t ss,uint16_t tr);
/* Zero on success. Nonzero reason leaves dest unchanged. Both kernel
 * slots must be empty; the ordinary kernel root is not a diagnostic root. */
unsigned cabi_probe_merge_status(uint64_t *dest,const uint64_t *kernel,const uint64_t *user);
#if defined(__x86_64__)
uint32_t cabi_probe_hardware(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase);
#endif
#endif
