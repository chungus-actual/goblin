#include <sys/types.h>
#include <stdint.h>

// Starts argv[0]=path in a new session on a fresh PTY. Returns the child pid (the session id
// of everything it starts) or -1; *master gets the non-blocking, close-on-exec master fd.
pid_t goblin_pty_start(const char *path, char *const argv[], const char *cwd, char *const env[], int columns, int rows, int *master);
int goblin_pty_resize(int fd, int columns, int rows);
// SIGHUP to the session's process groups, the way a closing terminal tells its shell.
void goblin_pty_hangup(pid_t sid);
// SIGKILL to every process still in the session; reaps the leader unless it was already reaped.
void goblin_pty_kill(pid_t sid, int reaped);

// every pid on the system; returns the count written (at most max)
int goblin_all_pids(pid_t *out, int max);
// CPU time (ns, user + system) and physical footprint (bytes) of a process; 0 on success
int goblin_proc_usage(pid_t pid, uint64_t *cpu_ns, uint64_t *footprint);
// a process's current directory; 0 on success
int goblin_proc_cwd(pid_t pid, char *buf, int len);
// whole-machine CPU ticks (busy, total) and memory (used as Activity Monitor counts it, total)
int goblin_cpu_ticks(uint64_t *busy, uint64_t *total);
int goblin_memory(uint64_t *used, uint64_t *total);
