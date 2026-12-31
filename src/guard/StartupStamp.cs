using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ClaudeGuard
{
    // Only fingerprints of a successful startup are stored, never a configuration or node.
    internal sealed class StartupStamp
    {
        internal readonly string Targets;
        internal readonly string Proxy;
        internal static string Location { get { return Path.Combine(TransparentDesktop.Root, "startup.sha256"); } }

        internal static string Hash(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        }

        static string Identity(string path)
        {
            var file = new FileInfo(path);
            return file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
        }

        internal StartupStamp(TransparentConfig cfg, string environment)
        {
            var targets = FirewallWatch.RequiredRules(cfg).Values.OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
            Targets = Hash(typeof(StartupStamp).Module.ModuleVersionId + "\n" +
                String.Join("\n", targets.Select(Identity)));
            Proxy = Hash(Targets + "\n" + Identity(cfg.Core) + "\n" + cfg.ExpectedExitIP + "\n" +
                cfg.MihomoJson + "\n" + (cfg.Interfaces.Length > 1 ? String.Join(",", cfg.Interfaces) + "\n" : "") + environment);
        }

        internal static StartupStamp Current(TransparentConfig cfg)
        {
            string path = GuardPaths.DefaultConfig;
            return new StartupStamp(cfg, File.Exists(path) ? TransparentDesktop.Read(path) : "");
        }

        internal static string[] Load(string path)
        {
            try
            {
                string[] fields = TransparentDesktop.Read(path).Split('.');
                if (fields.Length == 2 && fields[0].Length == 64 && fields[0].All(Uri.IsHexDigit) &&
                    (fields[1].Length == 0 || (fields[1].Length == 64 && fields[1].All(Uri.IsHexDigit)))) return fields;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { }
            catch (DecoderFallbackException) { }
            return null;
        }

        internal static void Invalidate()
        {
            try { File.Delete(Location); }
            catch (IOException) { GuardLog.Write("Cannot invalidate startup fingerprint."); }
            catch (UnauthorizedAccessException) { GuardLog.Write("Cannot invalidate startup fingerprint."); }
        }

        // A failed proxy/region validation only revokes authority to skip that validation.
        // Keep the independently verified target inventory for a faster (but full-proxy) retry.
        internal static void InvalidateProxy()
        {
            string[] saved = Load(Location);
            if (saved == null) { Invalidate(); return; }
            if (saved[1].Length == 0) return;
            try
            {
                string tmp = Location + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(tmp, saved[0] + ".", TransparentDesktop.Utf8);
                    if (File.Exists(Location)) File.Replace(tmp, Location, null);
                    else File.Move(tmp, Location);
                }
                finally { File.Delete(tmp); }
            }
            catch (IOException) { Invalidate(); }
            catch (UnauthorizedAccessException) { Invalidate(); }
        }

        internal void Save(string path)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                try
                {
                    File.WriteAllText(tmp, Targets + "." + Proxy, TransparentDesktop.Utf8);
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                finally { File.Delete(tmp); }
            }
            catch (IOException) { GuardLog.Write("Startup fingerprint unavailable; next startup will recheck."); }
            catch (UnauthorizedAccessException) { GuardLog.Write("Cannot save startup fingerprint."); }
        }
    }
}
