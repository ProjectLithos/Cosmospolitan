.section .text.boot,"ax"
.code32
.long 0x1badb002,0,-0x1badb002
.global _start
_start:
 cld
 xor %eax,%eax
 mov $0x1000,%edi
 mov $6144,%ecx
 rep stosl
 cli
 mov $0x2003,%eax
 mov %eax,0x1000
 mov %eax,0x1800
 xor %ecx,%ecx
1:
 mov %ecx,%eax
 shl $12,%eax
 add $0x3003,%eax
 mov %eax,0x2000(,%ecx,8)
 inc %ecx
 cmp $4,%ecx
 jne 1b
 xor %ecx,%ecx
2:
 mov %ecx,%eax
 shl $21,%eax
 or $0x83,%eax
 mov %eax,0x3000(,%ecx,8)
 inc %ecx
 cmp $2048,%ecx
 jne 2b
 mov $tramp,%esi
 mov $0x8000,%edi
 mov $endtramp-tramp,%ecx
 cld
 rep movsb
 lgdt desc
 jmp pm
.align 8
gdt:
 .quad 0,0x00af9a000000ffff,0x00cf92000000ffff,0x00cf9a000000ffff
desc: .word 31
 .long gdt
.code16
tramp:
 cli
 xor %ax,%ax
 mov %ax,%ds
 addr32 lgdtl desc
 mov %cr0,%eax
 or $1,%eax
 mov %eax,%cr0
 ljmpl $24,$pm
endtramp:
.code32
pm:
 mov $16,%ax
 mov %ax,%ds
 mov %ax,%es
 mov %ax,%ss
 mov $0x620,%eax
 mov %eax,%cr4
 mov $0x1000,%eax
 mov %eax,%cr3
 mov $0xc0000080,%ecx
 rdmsr
 or $256,%eax
 wrmsr
 mov $0x80000011,%eax
 mov %eax,%cr0
 ljmp $8,$lm
.code64
lm:
 mov $1,%eax
 cpuid
 shr $24,%ebx
 mov %ebx,%edi
 shl $15,%ebx
 lea stacks+32768(%rbx),%rsp
 call boot
 ud2
.global timer
timer:
 push %rax
 push %rcx
 push %rdx
 push %rsi
 push %rdi
 push %r8
 push %r9
 push %r10
 push %r11
 push %rbx
 mov %rsp,%rbx
 and $-16,%rsp
 call tick
 mov %rbx,%rsp
 pop %rbx
 pop %r11
 pop %r10
 pop %r9
 pop %r8
 pop %rdi
 pop %rsi
 pop %rdx
 pop %rcx
 pop %rax
 iretq
.bss
.align 16
stacks: .skip 2097152
.section .note.GNU-stack,"",@progbits
