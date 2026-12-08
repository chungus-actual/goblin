// The PTY launcher from Relay's macOS host (RelayPTY.c), generalized to any argv and start folder,
// plus the process accounting the NAV needs (what Windows gets from the tab's job object).
#include "GoblinPTY.h"
#include <util.h>
#include <unistd.h>
#include <fcntl.h>
#include <errno.h>
#include <signal.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/wait.h>
#include <sys/sysctl.h>
#include <libproc.h>
#include <sys/resource.h>
#include <mach/mach.h>
#include <mach/mach_time.h>

pid_t goblin_pty_start(const char *path, char *const argv[], const char *cwd, char *const env[], int columns, int rows, int *master) {
    struct winsize size = { .ws_row = rows, .ws_col = columns };
    // Everything is built before fork: the child only makes async-signal-safe calls until exec.
    int descriptorLimit = getdtablesize();
    pid_t child = forkpty(master, NULL, NULL, &size);
    if (child == 0) {
        for (int fd = 3; fd < descriptorLimit; fd++) close(fd);
        sigset_t mask; sigemptyset(&mask); sigprocmask(SIG_SETMASK, &mask, NULL);
        for (int sig = 1; sig < NSIG; sig++) signal(sig, SIG_DFL);
        if (chdir(cwd) != 0) _exit(126);
        execve(path, argv, env);
        _exit(127);
    }
    if (child > 0) {
        fcntl(*master, F_SETFD, FD_CLOEXEC);
        fcntl(*master, F_SETFL, O_NONBLOCK);
    }
    return child;
}

int goblin_pty_resize(int fd, int columns, int rows) {
    struct winsize size = { .ws_row = rows, .ws_col = columns };
    return ioctl(fd, TIOCSWINSZ, &size);
}

int goblin_all_pids(pid_t *out, int max) {
    int n = proc_listallpids(out, max * (int)sizeof(pid_t));
    return n < 0 ? 0 : (n > max ? max : n);
}

static void each_in_session(pid_t sid, int sig) {
    int count = proc_listallpids(NULL, 0);
    if (count <= 0) return;
    pid_t *pids = calloc(count + 256, sizeof(pid_t));
    if (!pids) return;
    count = proc_listallpids(pids, (count + 256) * (int)sizeof(pid_t));
    for (int i = 0; i < count; i++)
        if (pids[i] > 0 && pids[i] != sid && getsid(pids[i]) == sid) kill(pids[i], sig);
    free(pids);
}

void goblin_pty_hangup(pid_t sid) {
    if (sid <= 0) return;
    each_in_session(sid, SIGHUP);
    kill(-sid, SIGHUP);
    kill(sid, SIGHUP);
    kill(sid, SIGCONT);
}

void goblin_pty_kill(pid_t sid, int reaped) {
    if (sid <= 0) return;
    // The unreaped session leader reserves this session id. Include foreground and background
    // job groups, not just the login shell's process group.
    each_in_session(sid, SIGKILL);
    if (reaped) return; // the pid may already belong to someone else
    kill(-sid, SIGKILL);
    kill(sid, SIGKILL);
    while (waitpid(sid, NULL, 0) < 0 && errno == EINTR) {}
}

int goblin_proc_usage(pid_t pid, uint64_t *cpu_ns, uint64_t *footprint) {
    static mach_timebase_info_data_t tb;
    if (tb.denom == 0) mach_timebase_info(&tb);
    struct rusage_info_v2 ri;
    if (proc_pid_rusage(pid, RUSAGE_INFO_V2, (rusage_info_t *)&ri) != 0) return -1;
    // ri_*_time is in mach absolute time units (ticks of 41.67 ns on Apple silicon)
    *cpu_ns = (ri.ri_user_time + ri.ri_system_time) * tb.numer / tb.denom;
    *footprint = ri.ri_phys_footprint;
    return 0;
}

int goblin_proc_cwd(pid_t pid, char *buf, int len) {
    struct proc_vnodepathinfo vpi;
    if (proc_pidinfo(pid, PROC_PIDVNODEPATHINFO, 0, &vpi, sizeof(vpi)) != (int)sizeof(vpi)) return -1;
    strlcpy(buf, vpi.pvi_cdir.vip_path, len);
    return buf[0] ? 0 : -1;
}

int goblin_cpu_ticks(uint64_t *busy, uint64_t *total) {
    host_cpu_load_info_data_t info;
    mach_msg_type_number_t count = HOST_CPU_LOAD_INFO_COUNT;
    if (host_statistics(mach_host_self(), HOST_CPU_LOAD_INFO, (host_info_t)&info, &count) != KERN_SUCCESS) return -1;
    uint64_t user = info.cpu_ticks[CPU_STATE_USER], sys = info.cpu_ticks[CPU_STATE_SYSTEM],
             nice = info.cpu_ticks[CPU_STATE_NICE], idle = info.cpu_ticks[CPU_STATE_IDLE];
    *busy = user + sys + nice; *total = user + sys + nice + idle;
    return 0;
}

int goblin_memory(uint64_t *used, uint64_t *total) {
    int mib[2] = { CTL_HW, HW_MEMSIZE }; uint64_t mem = 0; size_t sz = sizeof(mem);
    if (sysctl(mib, 2, &mem, &sz, NULL, 0) != 0) return -1;
    vm_statistics64_data_t vm;
    mach_msg_type_number_t count = HOST_VM_INFO64_COUNT;
    if (host_statistics64(mach_host_self(), HOST_VM_INFO64, (host_info64_t)&vm, &count) != KERN_SUCCESS) return -1;
    vm_size_t page = 0; host_page_size(mach_host_self(), &page);
    // app memory + wired + compressed, as Activity Monitor's "Memory Used"
    uint64_t app = vm.internal_page_count > vm.purgeable_count ? vm.internal_page_count - vm.purgeable_count : 0;
    *used = (app + vm.wire_count + vm.compressor_page_count) * (uint64_t)page;
    *total = mem;
    return 0;
}
