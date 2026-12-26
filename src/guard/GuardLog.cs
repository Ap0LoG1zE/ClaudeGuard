using System;
using System.IO;
using System.Text;

namespace ClaudeGuard
{
    public static class GuardLog
    {
        private static readonly object Sync = new object();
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
    }
}
