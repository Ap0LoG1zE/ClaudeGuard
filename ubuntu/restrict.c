// Ubuntu x86-64. Apply inherited restrictions before executing Electron.
#include <errno.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/landlock.h>
#include <linux/seccomp.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/syscall.h>
#include <unistd.h>

#define LOAD(field) BPF_STMT(BPF_LD|BPF_W|BPF_ABS, offsetof(struct seccomp_data, field))
#define IF_EQ(v,t,f) BPF_JUMP(BPF_JMP|BPF_JEQ|BPF_K, v, t, f)
#define ALLOW BPF_STMT(BPF_RET|BPF_K, SECCOMP_RET_ALLOW)
#define DENY BPF_STMT(BPF_RET|BPF_K, SECCOMP_RET_ERRNO|EPERM)

static void check(long result, const char *action) {
    if (result < 0) {
        perror(action);
        exit(125);
    }
}

int main(int argc, char **argv) {
    if (argc < 3) return 125;
    int port = atoi(argv[1]);
    if (port < 1 || port > 65535) return 125;
    check(prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0), "no_new_privs");
    struct landlock_ruleset_attr rules = {
        .handled_access_net = LANDLOCK_ACCESS_NET_CONNECT_TCP
    };
    int fd = syscall(SYS_landlock_create_ruleset, &rules, sizeof(rules), 0);
    check(fd, "Landlock TCP ruleset");
    struct landlock_net_port_attr proxy = {
        .allowed_access = LANDLOCK_ACCESS_NET_CONNECT_TCP, .port = port
    };
    check(syscall(SYS_landlock_add_rule, fd, LANDLOCK_RULE_NET_PORT, &proxy, 0), "port rule");
    check(syscall(SYS_landlock_restrict_self, fd, 0), "restrict_self");
    close(fd);

    // Keep Unix IPC and netlink. Only allow stream TCP for Internet sockets.
    struct sock_filter code[] = {
        LOAD(arch), IF_EQ(AUDIT_ARCH_X86_64, 1, 0), DENY,
        LOAD(nr),
        BPF_JUMP(BPF_JMP|BPF_JSET|BPF_K, 0x40000000, 0, 1), DENY,
        IF_EQ(SYS_io_uring_setup, 0, 1), DENY,
        IF_EQ(SYS_socket, 1, 0), ALLOW,
        LOAD(args[0]),
        IF_EQ(AF_UNIX, 0, 1), ALLOW,
        IF_EQ(AF_NETLINK, 0, 1), ALLOW,
        IF_EQ(AF_INET, 2, 0), IF_EQ(AF_INET6, 1, 0), DENY,
        LOAD(args[1]), BPF_STMT(BPF_ALU|BPF_AND|BPF_K, 15),
        IF_EQ(SOCK_STREAM, 1, 0), DENY,
        LOAD(args[2]), IF_EQ(0, 1, 0), IF_EQ(6, 0, 1), ALLOW, DENY
    };
    struct sock_fprog prog = { .len = sizeof(code)/sizeof(code[0]), .filter = code };
    check(prctl(PR_SET_SECCOMP, SECCOMP_MODE_FILTER, &prog), "seccomp");
    execvp(argv[2], argv+2);
    perror("exec");
    return 125;
}
