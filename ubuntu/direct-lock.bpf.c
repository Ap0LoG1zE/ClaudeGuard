// SPDX-License-Identifier: MIT OR GPL-2.0-only
// Optional system policy. Check the executable's dentry, not the mutable task name.
// Keep prior LSM denials and never change traffic for unrelated executables.
#include <linux/bpf.h>
#include <bpf/bpf_core_read.h>
#include <bpf/bpf_helpers.h>
#include <bpf/bpf_tracing.h>
#include <bpf/bpf_endian.h>

#pragma clang attribute push (__attribute__((preserve_access_index)), apply_to = record)
struct qstr { const unsigned char *name; };
struct dentry { struct dentry *d_parent; struct qstr d_name; };
struct file { struct { struct dentry *dentry; } f_path; };
struct mm_struct { struct file *exe_file; };
struct task_struct { struct mm_struct *mm; };
struct sockaddr { unsigned short sa_family; };
#pragma clang attribute pop

static __always_inline int matches(struct dentry *d, const char *target, int len)
{
    char name[32] = {};
    long n = bpf_probe_read_kernel_str(name, sizeof(name), BPF_CORE_READ(d, d_name.name));
    return n == len && bpf_strncmp(name, sizeof(name), target) == 0;
}
#define IS(d, s) matches(d, s, sizeof(s))

static __always_inline int protected_app(void)
{
    struct task_struct *task = bpf_get_current_task_btf();
    struct dentry *d = BPF_CORE_READ(task, mm, exe_file, f_path.dentry);
    if (!d) return 0;
    if (IS(d, "claude") || IS(d, "claude-desktop")) return 1;
    d = BPF_CORE_READ(d, d_parent);
    if (IS(d, "claude-desktop")) return 1;
    return IS(d, "versions") && IS(BPF_CORE_READ(d, d_parent), "claude");
}

SEC("lsm/socket_connect")
int BPF_PROG(cg_connect, struct socket *sock, struct sockaddr *addr, int len, int ret)
{
    if (ret || !addr || len < 2) return ret;
    unsigned short family = addr->sa_family;
    if (family != 2 && family != 10) return 0;
    if (!protected_app()) return 0;
    // The forwarding proxy listens exclusively on IPv4 localhost.
    __be32 ip = 0;
    if (family != 2 || len < 16 ||
        bpf_probe_read_kernel(&ip, sizeof(ip), (char *)addr + 4)) return -13;
    return ip == bpf_htonl(0x7f000001) ? 0 : -13;
}

SEC("lsm/socket_create")
int BPF_PROG(cg_create, int family, int type, int protocol, int kern, int ret)
{
    if (ret || kern || (family != 2 && family != 10)) return ret;
    // Prevent datagram sendto without a preceding connect.
    if (type == 1 && (protocol == 0 || protocol == 6)) return 0;
    return protected_app() ? -13 : 0;
}

char LICENSE[] SEC("license") = "Dual MIT/GPL";
