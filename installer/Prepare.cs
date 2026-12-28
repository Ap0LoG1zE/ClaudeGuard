using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using ClaudeGuard;

// Runs without elevation in Setup's private staging directory. No service or firewall writes.
internal static class Prepare
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static void Template(string name, string output, params string[] changes)
    {
        var cfg = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(name));
        for (int i = 0; i < changes.Length; i += 2) cfg[changes[i]] = changes[i+1];
        var text = new StringBuilder();
        foreach (var item in cfg)
        {
            if (text.Length > 0) text.AppendLine(",");
            text.Append("  " + Json.Serialize(item.Key) + ": " + Json.Serialize(item.Value));
        }
        File.WriteAllText(output, "{\r\n" + text + "\r\n}\r\n", new UTF8Encoding(false));
    }

    public static int Main(string[] args)
    {
        try
        {
            string destination = Path.GetFullPath(args[0]);
            string desktop;
            try { desktop = DesktopUpdate.Registered(); }
            catch (Exception) { return 11; }
            using (var zip = ZipFile.OpenRead("mihomo.zip"))
            {
                var entry = zip.GetEntry("mihomo-windows-amd64-v1.exe");
                if (entry == null || entry.Length > 150000000) return 12;
                entry.ExtractToFile("mihomo.exe", true);
            }
            Template("transparent.example.json","settings.json","desktop",desktop,
                "core", Path.Combine(destination,@"Mihomo-B\mihomo.exe"));
            Template("environment.example.json","config.json","pythonExe",Path.Combine(destination,@"Cleaner\python.exe"),
                "sanitizerScript",Path.Combine(destination,@"Cleaner\sanitize_uploads.py"));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 13; }
    }
}
