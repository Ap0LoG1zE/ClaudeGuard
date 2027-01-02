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
struct list_head { struct list_head *next, *prev; };
struct user_namespace { int level; };
struct net { struct user_namespace *user_ns; struct list_head dev_base_head; };
struct nsproxy { struct net *net_ns; };
struct task_struct { struct mm_struct *mm; struct nsproxy *nsproxy; };
struct sock { struct { struct { struct net *net; } skc_net; } __sk_common; };
struct socket { struct sock *sk; };
struct sockaddr { unsigned short sa_family; };
#pragma clang attribute pop

static __always_inline int matches(struct dentry *d, const char *target, int len)
{
    char name[32] = {};
    long n = bpf_probe_read_kernel_str(name, sizeof(name), BPF_CORE_READ(d, d_name.name));
    return n == len && bpf_strncmp(name, sizeof(name), target) == 0;
}
#define IS(d, s) matches(d, s, sizeof(s))

struct {
    __uint(type, BPF_MAP_TYPE_TASK_STORAGE);
    __uint(map_flags, BPF_F_NO_PREALLOC);
    __type(key, int);
    __type(value, int);
} descendants SEC(".maps");

static __always_inline int protected_app(void)
{
    struct task_struct *task = bpf_get_current_task_btf();
    if (bpf_task_storage_get(&descendants, task, 0, 0)) return 1;
    struct dentry *d = BPF_CORE_READ(task, mm, exe_file, f_path.dentry);
    if (!d) return 0;
    if (IS(d, "claude") || IS(d, "claude-desktop")) return 1;
    if (IS(d, "codex") || IS(d, "codex-desktop") || IS(d, "Codex") || IS(d, "ChatGPT")) return 1;
    d = BPF_CORE_READ(d, d_parent);
    if (IS(d, "claude-desktop")) return 1;
    return IS(d, "versions") && IS(BPF_CORE_READ(d, d_parent), "claude");
}

// Carry the policy over fork, reparenting and exec of a generic helper.
SEC("lsm/task_alloc")
int BPF_PROG(cg_fork, struct task_struct *child, unsigned long flags, int ret)
{
    if (ret || !protected_app()) return ret;
    int value = 1;
    return bpf_task_storage_get(&descendants, child, &value,
                                BPF_LOCAL_STORAGE_GET_F_CREATE) ? 0 : -12;
}

// A rootless private network with only the mandatory loopback device
// has no external interface. Check the socket namespace as well as the task.
static __always_inline int isolated(struct socket *sock)
{
    struct task_struct *task = bpf_get_current_task_btf();
    struct net *net = BPF_CORE_READ(task, nsproxy, net_ns);
    if (!net || BPF_CORE_READ(net, user_ns, level) < 1) return 0;
    if (sock && BPF_CORE_READ(sock, sk, __sk_common.skc_net.net) != net) return 0;
    struct list_head *head = BPF_CORE_READ(net, dev_base_head.next);
    return head && head == BPF_CORE_READ(net, dev_base_head.prev);
}

SEC("lsm/socket_connect")
int BPF_PROG(cg_connect, struct socket *sock, struct sockaddr *addr, int len, int ret)
{
    if (ret || !addr || len < 2) return ret;
    unsigned short family = addr->sa_family;
    if (family != 2 && family != 10) return 0;
    if (!protected_app() || isolated(sock)) return 0;
    // The forwarding proxy listens exclusively on IPv4 localhost.
    __be32 ip = 0;
    __be16 port = 0;
    if (family != 2 || len < 16 ||
        bpf_probe_read_kernel(&port, sizeof(port), (char *)addr + 2) ||
        port != bpf_htons(17897) ||
        bpf_probe_read_kernel(&ip, sizeof(ip), (char *)addr + 4)) return -13;
    return ip == bpf_htonl(0x7f000001) ? 0 : -13;
}

SEC("lsm/socket_create")
int BPF_PROG(cg_create, int family, int type, int protocol, int kern, int ret)
{
    if (ret || kern || (family != 2 && family != 10)) return ret;
    // Prevent datagram sendto without a preceding connect.
    if (type == 1 && (protocol == 0 || protocol == 6)) return 0;
    return protected_app() && !isolated(0) ? -13 : 0;
}

char LICENSE[] SEC("license") = "Dual MIT/GPL";
