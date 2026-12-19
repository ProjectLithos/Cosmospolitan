/* Opt-in, bounded hardware diagnostic; not a general user-mode scheduler. BSD-3-Clause. */
#ifndef COSMOS_CABI_X64_PROBE_H
#define COSMOS_CABI_X64_PROBE_H
#include "cabi_x64_entry.h"
#define CABI_PROBE_BASE UINT64_C(0x400000000000)
#define CABI_SHELL_BASE CABI_PROBE_BASE
#define CABI_SHELL_CODE_BYTES UINT64_C(0x15b8)
#define CABI_SHELL_IMAGE_BYTES UINT64_C(0x6000)
#define CABI_SHELL_EXIT_RETURN (CABI_SHELL_BASE+UINT64_C(0x7b))
#define CABI_SHELL_TRAP_RETURN (CABI_SHELL_BASE+UINT64_C(0xa5))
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
#define CABI_IRQ_PREFIX 9u
#define CABI_IRQ_LENGTH (CABI_PROBE_LENGTH+CABI_IRQ_PREFIX)
/* State belongs to the kernel worker, never the application. */
typedef struct { uint64_t vector,rcx,r11,phase; } cabi_irq_continuation;
#define CABI_MANAGED_IRQ_FLAGS UINT64_C(0x10400) /* DF and RF; IRQ continuation only. */
#define CABI_MANAGED_IMAGE_MAX_SPAN UINT64_C(0x2000000)
/* Trusted loader-owned values, never supplied by the user application. */
typedef struct { uint64_t entry,trap_return,image_end; } cabi_managed_execution;
/* Zero on success; 1..9 identify frame checks, 10 is a separate RX walk failure. */
unsigned cabi_managed_frame_status(const cabi_x64_frame *frame,const cabi_irq_continuation *state,
    unsigned phase,int captured,const cabi_managed_execution *image);
int cabi_managed_frame_valid(const cabi_x64_frame *frame,const cabi_irq_continuation *state,
    unsigned phase,int captured,const cabi_managed_execution *image);
int cabi_shell_frame_valid(const cabi_x64_frame *frame,const cabi_irq_continuation *state,unsigned phase,int captured);
int cabi_irq_code_valid(const uint8_t *code,size_t size);
int cabi_irq_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
int cabi_irq_resume_valid(const cabi_x64_frame *frame,const cabi_irq_continuation *state,unsigned phase);
int cabi_process_code_valid(const uint8_t *code,size_t size);
int cabi_process_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
int cabi_input_code_valid(const uint8_t *code,size_t size);
int cabi_input_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
int cabi_console_code_valid(const uint8_t *code,size_t size);
int cabi_console_frame_valid(const cabi_x64_frame *frame,unsigned phase,int captured);
/* Hardware result 1=captured, 2=user fault; 20..29=refused before activation.
 * 30..36 give descriptor/TSS-specific preflight failures;
 * 37..42 identify fixture or shadow-root refusal; 44=IRQ gate refusal.
 * IRQ variant additionally returns 3 only after restoring the kernel and
 * delivering the captured vector; caller must resume the same phase.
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
/* General inactive root constructor: conflict 43 for a kernel slot other
 * than 128/255, 40 malformed user root, 41 overlapping buffers. */
unsigned cabi_merge_application_root(uint64_t *dest,const uint64_t *kernel,const uint64_t *user);
#if defined(__x86_64__)
uint32_t cabi_probe_hardware_managed(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,
    cabi_irq_continuation *state,const cabi_managed_execution *image);
uint32_t cabi_probe_hardware_shell(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,cabi_irq_continuation *state);
uint32_t cabi_probe_hardware(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase);
uint32_t cabi_probe_hardware_irq(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,cabi_irq_continuation *state);
#endif
#endif
