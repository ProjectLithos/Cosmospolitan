#pragma once
/* Same trusted RSP0 continuation as vm118. The gate is retained for an
 * unexpected exit, but only a validated fault can complete a block. */
extern unsigned __attribute__((sysv_abi)) vm134_enter(uint64_t,uint64_t,uint64_t);
extern void vm134_trap(void),vm135_gate(void);
__asm__(
".text\n.global vm134_enter\nvm134_enter:\n"
"push %rbp; push %rbx; push %r12; push %r13; push %r14; push %r15\n"
"mov %rsp,8(%rdi); xor %eax,%eax; mov %ss,%ax; mov %rax,(%rdi); mov %rdi,%rsp\n"
"mov 16(%rsp),%r9; fxsave64 1024(%r9); fxrstor64 512(%r9); push %rdx; pushq 120(%r9); pushq 128(%r9); push %rsi; pushq 136(%r9)\n"
"mov 0(%r9),%r15; mov 8(%r9),%r14; mov 16(%r9),%r13; mov 24(%r9),%r12\n"
"mov 32(%r9),%r11; mov 40(%r9),%r10; mov 56(%r9),%r8; mov 64(%r9),%rbp\n"
"mov 72(%r9),%rdi; mov 80(%r9),%rsi; mov 88(%r9),%rdx; mov 96(%r9),%rcx\n"
"mov 104(%r9),%rbx; mov 112(%r9),%rax; mov 48(%r9),%r9; iretq\n"
".global vm134_trap\nvm134_trap:\n"
"cld; testb $3,16(%rsp); jz 9f\n"
"push %rax; push %rbx; push %rcx; push %rdx; push %rsi; push %rdi; push %rbp; push %r8; push %r9\n"
"push %r10; push %r11; push %r12; push %r13; push %r14; push %r15\n"
"mov 184(%rsp),%rdi; fxsave64 512(%rdi); fxrstor64 1024(%rdi); mov %rsp,%rsi; mov %cr2,%rdx; sub $8,%rsp; call vm134_capture; add $8,%rsp\n"
"mov %eax,%edx; add $168,%rsp; pop %rax; mov %ax,%ss; pop %rsp\n"
"pop %r15; pop %r14; pop %r13; pop %r12; pop %rbx; pop %rbp; mov %edx,%eax; ret\n"
".global vm135_gate\nvm135_gate:\n"
"cld; testb $3,8(%rsp); jz 9f; mov 56(%rsp),%rdi; fxrstor64 1024(%rdi)\n"
"add $40,%rsp; pop %rax; mov %ax,%ss; pop %rsp; pop %r15; pop %r14; pop %r13; pop %r12; pop %rbx; pop %rbp; xor %eax,%eax; ret\n"
"9: cli; hlt; jmp 9b\n");
