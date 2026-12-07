using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Goblin
{
    sealed class Shell
    {
        public string Id { get; set; }      // cc, pwsh, powershell, cmd, wsl:Ubuntu, bash
        public string Label { get; set; }   // CLAUDE CODE
        public string Short { get; set; }   // CC
        public string Kind { get; set; }    // icon key for the page
        public string Exe { get; set; }
        public string Args { get; set; }    // {cwd} is replaced with the start folder
    }

    static class Shells
    {
        public static List<Shell> Detect(string claudeOverride)
        {
            var list = new List<Shell>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);

            string claude = Exists(claudeOverride) ?? Exists(Path.Combine(home, ".local", "bin", "claude.exe")) ?? OnPath("claude.exe") ?? OnPath("claude.cmd");
            if (claude != null) list.Add(new Shell { Id = "cc", Label = "CLAUDE CODE", Short = "CC", Kind = "cc", Exe = claude, Args = "" });

            string pwsh = OnPath("pwsh.exe") ?? Exists(@"C:\Program Files\PowerShell\7\pwsh.exe");
            if (pwsh != null) list.Add(new Shell { Id = "pwsh", Label = "POWERSHELL 7", Short = "PWSH", Kind = "pwsh", Exe = pwsh, Args = "-NoLogo" });

            string ps = Exists(Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe"));
            if (ps != null) list.Add(new Shell { Id = "powershell", Label = "WINDOWS POWERSHELL", Short = "PS", Kind = "ps", Exe = ps, Args = "-NoLogo" });

            string cmd = Exists(Environment.GetEnvironmentVariable("ComSpec")) ?? Exists(Path.Combine(sys, "cmd.exe"));
            if (cmd != null) list.Add(new Shell { Id = "cmd", Label = "COMMAND PROMPT", Short = "CMD", Kind = "cmd", Exe = cmd, Args = "" });

            string wsl = Exists(Path.Combine(sys, "wsl.exe"));
            if (wsl != null)
                foreach (var d in WslDistros())
                    list.Add(new Shell { Id = "wsl:" + d, Label = d.ToUpperInvariant(), Short = d.ToUpperInvariant(), Kind = "wsl", Exe = wsl, Args = "-d " + d + " --cd \"{cwd}\"" });

            string bash = Exists(@"C:\Program Files\Git\bin\bash.exe");
            if (bash != null) list.Add(new Shell { Id = "bash", Label = "GIT BASH", Short = "BASH", Kind = "bash", Exe = bash, Args = "--login -i" });
            return list;
        }

        public static string CommandLine(Shell s, string cwd, string extra)
        {
            // a trailing backslash would escape the closing quote ("E:\" -> E:" ...), so double it
            string args = (s.Args ?? "").Replace("{cwd}", cwd.EndsWith("\\") ? cwd + "\\" : cwd);
            if (!string.IsNullOrWhiteSpace(extra)) args = (args + " " + extra.Trim()).Trim();
            string exe = Quote(s.Exe);
            if (s.Exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || s.Exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                return Quote(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe") + " /d /c \"" + exe + (args.Length > 0 ? " " + args : "") + "\"";
            return args.Length > 0 ? exe + " " + args : exe;
        }

        static IEnumerable<string> WslDistros()
        {
            var names = new List<string>();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                {
                    if (k == null) return names;
                    string def = k.GetValue("DefaultDistribution") as string;
                    foreach (var sub in k.GetSubKeyNames())
                        using (var d = k.OpenSubKey(sub))
                        {
                            var n = d?.GetValue("DistributionName") as string;
                            if (string.IsNullOrEmpty(n) || n.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
                            if (sub == def) names.Insert(0, n); else names.Add(n);
                        }
                }
            }
            catch { }
            return names;
        }

        static string Quote(string s) => s.Contains(" ") && !s.StartsWith("\"") ? "\"" + s + "\"" : s;
        static string Exists(string p) => !string.IsNullOrEmpty(p) && File.Exists(p) ? p : null;
        static string OnPath(string name)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try { var p = Path.Combine(dir.Trim().Trim('"'), name); if (File.Exists(p)) return p; } catch { }
            }
            return null;
        }
    }
}
