using System;
using System.IO;
using System.Text;

namespace ClaudeGuard
{
    public static class GuardLog
    {
        private static readonly object Sync = new object();
        private const int MaxLogFiles = 5;

        public static void Write(string message)
        {
            try
            {
                lock (Sync)
                {
                    string path = GuardPaths.LogFile;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz") + " | " + message + Environment.NewLine;
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public static void CleanupOnStartup()
        {
            try
            {
                string dir = Path.GetDirectoryName(GuardPaths.LogFile);
                if (!Directory.Exists(dir)) return;
                FileInfo[] logs = new DirectoryInfo(dir).GetFiles("*.log");
                if (logs.Length <= MaxLogFiles) return;
                Array.Sort(logs, delegate(FileInfo a, FileInfo b)
                {
                    int byTime = a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc);
                    return byTime != 0 ? byTime : string.Compare(a.Name, b.Name, true);
                });
                for (int i = 0; i < logs.Length - MaxLogFiles; i++)
                {
                    try { logs[i].Delete(); } catch { }
                }
            }
            catch { }
        }
    }
}
