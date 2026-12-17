/* Fixed hardware fixture. Never execute against a host OS syscall ABI. BSD-3-Clause. */
.text
.global probe
probe:
 mov $0x04000000,%ecx
1: dec %ecx
 jne 1b
 mov %rdi,%r12
 mov $0x101,%eax
 lea -8(%rsp),%rdi
 syscall
 test %rax,%rax
 jne fail
 cmpq $0,-8(%rsp)
 je fail
 mov $0x101,%eax
 mov %r12,%rdi
 syscall
 cmp $-9,%rax
 jne fail
 mov $0x100,%eax
 mov $42,%edi
 syscall
fail: ud2

.section .note.GNU-stack,"",@progbits
