using System;
using System.Collections;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Goblin
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, @"Local\Goblin.Single" + State.Suffix, out bool first))
            {
                if (!first && Forward(args)) return;

                // Tabs start like a fresh terminal: nothing inherited from whatever launched us.
                foreach (DictionaryEntry v in Environment.GetEnvironmentVariables())
                {
                    var k = (string)v.Key;
                    if (k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || k.StartsWith("WT_", StringComparison.OrdinalIgnoreCase))
                        Environment.SetEnvironmentVariable(k, null);
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(args));
            }
        }

        static bool Forward(string[] args)
        {
            try
            {
                using (var c = new NamedPipeClientStream(".", MainForm.PipeName, PipeDirection.Out))
                {
                    c.Connect(1500);
                    Native.AllowSetForegroundWindow(-1);
                    // relative dirs resolve here, not against the running window's cwd
                    var full = Array.ConvertAll(args, a => Directory.Exists(a) ? Path.GetFullPath(a) : a);
                    var b = Encoding.UTF8.GetBytes(string.Join("\n", full) + "\n");
                    c.Write(b, 0, b.Length);
                }
                return true;
            }
            catch { return false; }
        }
    }
}
