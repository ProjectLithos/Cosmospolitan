/* Fixed interactive ABI diagnostic. All waits occur in the restored kernel. */
.text
.global probe_input
probe_input:
 mov 32(%rdi),%r12
 mov 40(%rdi),%r13
 mov %r13,%rdi
 lea prompt(%rip),%rsi
 mov $(prompt_end-prompt),%edx
 lea -8(%rsp),%r10
 mov $0x300,%eax
 syscall
 test %rax,%rax
 jne fail
 mov %r12,%rdi
 movabs $0x7ffffffff000,%rsi
 mov $1,%edx
 xor %r10d,%r10d
 lea -8(%rsp),%r8
 mov $0x301,%eax
 syscall
 cmp $-9,%rax
 jne fail
 lea -16(%rsp),%rsi
 mov $0x301,%eax
 syscall
 test %rax,%rax
 jne fail
 .byte 0x48,0x81,0x7c,0x24,0xf8
 .long 1
 jne fail
 cmpb $32,-16(%rsp)
 jb fail
 cmpb $126,-16(%rsp)
 ja fail
 mov %r13,%rdi
 lea -24(%rsp),%rsi
 lea -28(%rsp),%rdx
 xor %r8d,%r8d
 mov $0x305,%eax
 syscall
 test %rax,%rax
 jne fail
 cmpl $0,-24(%rsp)
 je fail
 cmpl $0,-28(%rsp)
 je fail
 lea -16(%rsp),%rsi
 mov $1,%edx
 lea -8(%rsp),%r10
 mov $0x300,%eax
 syscall
 test %rax,%rax
 jne fail
 .byte 0x48,0x81,0x7c,0x24,0xf8
 .long 1
 jne fail
 mov $0x100,%eax
 mov $42,%edi
 xor %esi,%esi
 xor %edx,%edx
 xor %r10d,%r10d
 syscall
fail: ud2
prompt: .ascii "Press one printable ASCII key: "
prompt_end:
.section .note.GNU-stack,"",@progbits
