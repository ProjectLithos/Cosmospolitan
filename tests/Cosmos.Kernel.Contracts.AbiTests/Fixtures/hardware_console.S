/* Fixed integer-only console diagnostic. Never run against a host OS. */
.text
.global probe_console
probe_console:
 mov 40(%rdi),%rdi
 mov $0x302,%eax
 lea style(%rip),%rsi
 mov $16,%edx
 syscall
 test %rax,%rax
 jne fail
 mov $0x300,%eax
 lea message(%rip),%rsi
 mov $(message_end-message),%edx
 lea -8(%rsp),%r10
 syscall
 test %rax,%rax
 jne fail
 .byte 0x48,0x81,0x7c,0x24,0xf8
 .long message_end-message
 jne fail
 mov $0x300,%eax
 movabs $0x7ffffffff000,%r10
 syscall
 cmp $-9,%rax
 jne fail
 mov $0x100,%eax
 mov $42,%edi
 xor %esi,%esi
 xor %edx,%edx
 xor %r10d,%r10d
 syscall
fail: ud2
style: .long 16,0x55ff55,0,0
message: .ascii "Hello from a Ring 3 ELF application!\n"
message_end:
.section .note.GNU-stack,"",@progbits
