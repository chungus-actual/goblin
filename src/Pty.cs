using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Goblin
{
    // One ConPTY + one process tree, held in a job object so closing the tab ends
    // every descendant and the job gives us CPU / process accounting for the NAV.
    sealed class Pty : IDisposable
    {
        IntPtr console, process;
        FileStream input, output;
        SafeFileHandle job;
        int disposed;
        readonly BlockingCollection<object> writes = new BlockingCollection<object>(512);
        // console handle (resize/close) and input pipe have separate locks, so a write stuck on a
        // full pipe can never hold up closing the console or killing the job
        readonly object consoleLock = new object(), inputLock = new object();
        readonly ManualResetEventSlim readerDone = new ManualResetEventSlim(false);
        public readonly int Pid;
        public readonly DateTime Started = DateTime.UtcNow;
        public SafeFileHandle Job => job;

        public Pty(string commandLine, string cwd, short cols, short rows, Action<string> receive, Action<int> exited)
        {
            IntPtr inRead = IntPtr.Zero, inWrite = IntPtr.Zero, outRead = IntPtr.Zero, outWrite = IntPtr.Zero, attrs = IntPtr.Zero;
            try
            {
                Check(CreatePipe(out inRead, out inWrite, IntPtr.Zero, 0));
                Check(CreatePipe(out outRead, out outWrite, IntPtr.Zero, 0));
                Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Coord(cols, rows), inRead, outWrite, 0, out console));
                CloseHandle(inRead); inRead = IntPtr.Zero; CloseHandle(outWrite); outWrite = IntPtr.Zero;

                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                attrs = Marshal.AllocHGlobal(size);
                Check(InitializeProcThreadAttributeList(attrs, 1, 0, ref size));
                Check(UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x00020016, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
                // STARTF_USESTDHANDLES with null handles: the child binds to the pseudoconsole even
                // when Goblin itself was started with redirected stdio (from a script or another shell).
                var si = new StartupInfoEx { StartupInfo = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfoEx)), Flags = 0x100 }, AttributeList = attrs };

                // CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT
                Check(CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, 0x00080004 | 0x400,
                    IntPtr.Zero, cwd, ref si, out var pi));
                try
                {
                    job = new SafeFileHandle(CreateJobObject(IntPtr.Zero, null), true);
                    Check(!job.IsInvalid);
                    var limits = new JobLimits { Basic = new BasicJobLimits { Flags = 0x2000 } }; // KILL_ON_JOB_CLOSE
                    Check(SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(JobLimits))));
                    Check(AssignProcessToJobObject(job, pi.Process));
                    if (ResumeThread(pi.Thread) == uint.MaxValue) Check(false);
                }
                catch { TerminateProcess(pi.Process, 1); CloseHandle(pi.Process); throw; }
                finally { CloseHandle(pi.Thread); }
                process = pi.Process; Pid = pi.ProcessId;

                input = new FileStream(new SafeFileHandle(inWrite, true), FileAccess.Write, 4096, false); inWrite = IntPtr.Zero;
                output = new FileStream(new SafeFileHandle(outRead, true), FileAccess.Read, 16384, false); outRead = IntPtr.Zero;

                var reader = new Thread(() =>
                {
                    try
                    {
                        using (var r = new StreamReader(output, new UTF8Encoding(false), false, 16384))
                        {
                            var buf = new char[16384]; int n;
                            while ((n = r.Read(buf, 0, buf.Length)) > 0) receive(new string(buf, 0, n));
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) { }
                    finally { readerDone.Set(); }
                }) { IsBackground = true, Name = "pty-read" };
                reader.Start();

                var writer = new Thread(() =>
                {
                    try
                    {
                        foreach (var item in writes.GetConsumingEnumerable())
                        {
                            if (disposed != 0) return;
                            if (item is string text)
                                lock (inputLock) { var b = Encoding.UTF8.GetBytes(text); input.Write(b, 0, b.Length); input.Flush(); }
                            else if (item is Coord c)
                                lock (consoleLock) { if (console != IntPtr.Zero) ResizePseudoConsole(console, c); }
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) { }
                }) { IsBackground = true, Name = "pty-write" };
                writer.Start();

                // The waiter owns the process handle. On exit it closes the console so the output pipe
                // reaches EOF, lets the reader drain the last lines, and only then reports the exit.
                var proc = process;
                var waiter = new Thread(() =>
                {
                    WaitForSingleObject(proc, uint.MaxValue);
                    GetExitCodeProcess(proc, out var code);
                    if (Volatile.Read(ref disposed) == 0)
                    {
                        CloseConsole();
                        readerDone.Wait(3000);
                        if (Volatile.Read(ref disposed) == 0) exited((int)code);
                    }
                    CloseHandle(proc);
                }) { IsBackground = true, Name = "pty-wait" };
                waiter.Start();
            }
            catch { Dispose(); throw; }
            finally
            {
                if (attrs != IntPtr.Zero) { DeleteProcThreadAttributeList(attrs); Marshal.FreeHGlobal(attrs); }
                foreach (var h in new[] { inRead, inWrite, outRead, outWrite }) if (h != IntPtr.Zero) CloseHandle(h);
            }
        }

        public void Write(string text) { if (disposed == 0 && !writes.IsAddingCompleted) writes.TryAdd(text); }
        public void Resize(short cols, short rows) { if (disposed == 0 && !writes.IsAddingCompleted && cols > 0 && rows > 0) writes.TryAdd(new Coord(cols, rows)); }

        public void Dispose() => Close(0);

        // Close the console first so the tree gets CTRL_CLOSE and can exit on its own; the job
        // (KILL_ON_JOB_CLOSE) takes whatever is still alive after graceMs.
        public Task Close(int graceMs)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return Task.FromResult(0);
            writes.CompleteAdding();
            var proc = process; process = IntPtr.Zero; // still owned (and closed) by the waiter
            var j = job; job = null;
            // ClosePseudoConsole can block until output drains: never on the UI thread, and never
            // in the way of the job kill.
            return Task.Run(() =>
            {
                var closing = Task.Run((Action)CloseConsole);
                if (proc != IntPtr.Zero && graceMs > 0) WaitForSingleObject(proc, (uint)graceMs);
                j?.Dispose();
                closing.Wait(2000);
                Task.Run(() => { lock (inputLock) { try { input?.Dispose(); } catch { } } }).Wait(1000);
                readerDone.Wait(1000);
                try { output?.Dispose(); } catch { }
            });
        }

        void CloseConsole()
        {
            lock (consoleLock) { if (console != IntPtr.Zero) { ClosePseudoConsole(console); console = IntPtr.Zero; } }
        }

        static void Check(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }

        [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; public Coord(short x, short y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] struct BasicJobLimits
        {
            public long ProcessTime, JobTime; public uint Flags; public UIntPtr MinWs, MaxWs;
            public uint ActiveProcesses; public UIntPtr Affinity; public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)] struct JobLimits
        {
            public BasicJobLimits Basic; public ulong R, W, O, RB, WB, OB;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct StartupInfo
        {
            public int cb; public string Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
            public short Show, Res2; public IntPtr Res3, In, Out, Err;
        }
        [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr AttributeList; }
        [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out IntPtr r, out IntPtr w, IntPtr a, uint s);
        [DllImport("kernel32.dll")] static extern int CreatePseudoConsole(Coord size, IntPtr i, IntPtr o, uint f, out IntPtr pc);
        [DllImport("kernel32.dll")] static extern int ResizePseudoConsole(IntPtr pc, Coord size);
        [DllImport("kernel32.dll")] static extern void ClosePseudoConsole(IntPtr pc);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr l, int c, int f, ref IntPtr s);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr l, uint f, IntPtr a, IntPtr v, IntPtr s, IntPtr p, IntPtr r);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref StartupInfoEx si, out ProcessInfo pi);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr a, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(SafeFileHandle j, int k, ref JobLimits l, uint n);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(SafeFileHandle j, IntPtr p);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(IntPtr t);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr p, uint c);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr p, out uint code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }
}
