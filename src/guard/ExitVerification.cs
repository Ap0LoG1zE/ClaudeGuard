using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    // Kept separate from the application inventory and firewall repair stamps.
    internal static class ExitVerification
    {
        internal static string Location { get { return Path.Combine(TransparentDesktop.Root, "verified-exit.json"); } }

        internal static bool Matches(string path, string key, GuardConfig options)
        {
            if (!File.Exists(path)) return false;
            object[] record;
            try { record = StrictJson.Parse(TransparentDesktop.Read(path)) as object[]; }
            catch (InvalidDataException) { return false; }
            catch (System.Text.DecoderFallbackException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            if (record == null || record.Length != 4 || record.Any(v => !(v is string))) return false;
            string[] parts = record.Cast<string>().ToArray();
            if (parts[0] != key || parts[3] != Digest(key,parts[1],parts[2])) return false;
            if (!options.allowedCountries.Contains(parts[1],StringComparer.OrdinalIgnoreCase) ||
                (options.allowedRegions.Count != 0 && !options.allowedRegions.Contains("*") &&
                 !options.allowedRegions.Contains(parts[2],StringComparer.OrdinalIgnoreCase)))
                return false;
            return true;
        }

        static string Digest(string key, string country, string region)
        {
            return StartupStamp.Hash(key + "\n" + country + "\n" + region);
        }

        internal static void Save(string path, string key, string[] region)
        {
            try { WriteRecord(path, key, region); }
            catch (IOException) { GuardLog.Write("Exit verification succeeded; cache write failed."); }
            catch (UnauthorizedAccessException) { GuardLog.Write("Exit verification succeeded; cache access denied."); }
        }

        static void WriteRecord(string path, string key, string[] region)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(new[] {
                    key, region[0], region[1], Digest(key,region[0],region[1]) }), TransparentDesktop.Utf8);
                if (File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            }
            finally { File.Delete(tmp); }
        }
    }
}
