/* Fixed parent. The child is an independently loaded, bounded fixture. */
.text
.global probe_process
probe_process:
 /* Invalid destination must not launch a child. */
 lea packet(%rip),%rdi
 mov $(packet_end-packet),%esi
 movabs $0x7ffffffff000,%rdx
 mov $0x102,%eax
 syscall
 cmp $-9,%rax
 jne fail
 lea -8(%rsp),%rdx
 mov $0x102,%eax
 syscall
 test %rax,%rax
 jne fail
 mov -8(%rsp),%rdi
 /* The first dynamically allocated handle is 3. */
 cmp $3,%rdi
 jne fail
 xor %esi,%esi
 lea -32(%rsp),%rdx
 mov $16,%r10d
 mov $0x103,%eax
 syscall
 test %rax,%rax
 jne fail
 cmpl $16,-32(%rsp)
 jne fail
 cmpl $1,-28(%rsp)
 jne fail
 cmpl $42,-24(%rsp)
 jne fail
 cmpl $0,-20(%rsp)
 jne fail
 xor %esi,%esi
 xor %edx,%edx
 xor %r10d,%r10d
 mov $1,%eax
 syscall
 test %rax,%rax
 jne fail
 lea -32(%rsp),%rdx
 mov $16,%r10d
 mov $0x103,%eax
 syscall
 cmp $-4,%rax
 jne fail
 mov $42,%edi
 xor %edx,%edx
 xor %r10d,%r10d
 mov $0x100,%eax
 syscall
fail: ud2
.balign 8,0
packet:
 .long packet_end-packet,1,0,0
 .quad 0,0,0
 .asciz "CabiChild"
packet_end:
.section .note.GNU-stack,"",@progbits
