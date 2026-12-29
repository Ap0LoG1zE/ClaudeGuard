using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeGuard
{
    // Owns client jobs for one tray RunLoop. Closing or invalidating a client job only
    // releases its handles; trusted roots are never inferred from a PID or image path.
    internal sealed class ClientJobs : IDisposable
    {
        internal enum Role
        {
            Desktop,
            Codex,
            CodexCli,
            ClaudeCode
        }

        sealed class Entry
        {
            internal int Port;
            internal string[] Paths;
            internal TransparentJob Job;
        }

        readonly object sync = new object();
        readonly Dictionary<Role, Entry> entries = new Dictionary<Role, Entry>();
        bool disposed;

        internal ClientJobs() { }

        static string[] Normalize(string[] executables)
        {
            if (executables == null || executables.Length == 0)
                throw new ArgumentException("At least one client executable is required.", "executables");
            var unique = new List<string>();
            foreach (string executable in executables)
            {
                if (String.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable))
                    throw new ArgumentException("Client executable paths must be absolute.", "executables");
                string full = Path.GetFullPath(executable);
                if (!unique.Contains(full, StringComparer.OrdinalIgnoreCase)) unique.Add(full);
            }
            unique.Sort(StringComparer.OrdinalIgnoreCase);
            return unique.ToArray();
        }

        static bool Same(string[] left, string[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!String.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        internal TransparentJob Acquire(Role role, string executable, int port)
        {
            return Acquire(role, new[] { executable }, port);
        }

        // Same role, absolute executable set and proxy port reuses the original job and
        // its retained native handles. Any mismatch drops the old job without killing clients.
        internal TransparentJob Acquire(Role role, string[] executables, int port)
        {
            string[] paths = Normalize(executables);
            if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException("port");
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("ClientJobs");
                Entry current;
                if (entries.TryGetValue(role, out current) && current.Port == port && Same(current.Paths, paths))
                    return current.Job;
                TransparentJob created = TransparentJob.Client();
                if (current != null) current.Job.Dispose();
                entries[role] = new Entry { Port = port, Paths = paths, Job = created };
                return created;
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                var owned = new List<TransparentJob>();
                foreach (Entry entry in entries.Values) owned.Add(entry.Job);
                entries.Clear();
                foreach (TransparentJob job in owned) job.Dispose();
            }
        }
    }
}
