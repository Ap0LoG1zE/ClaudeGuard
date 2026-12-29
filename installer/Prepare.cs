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

    // Cache the installed package artwork outside versioned WindowsApps paths.
    static void PackageIcon(string root, string output)
    {
        var frames = new SortedDictionary<int,byte[]>();
        foreach (int size in new[] {16,20,24,32,40,48,64,96,128,256})
        {
            string file = Path.Combine(root, "Assets", "Square44x44Logo.targetsize-" + size + "_altform-unplated.png");
            if (!File.Exists(file)) continue;
            byte[] data = File.ReadAllBytes(file);
            using (var stream = new MemoryStream(data))
            using (var image = System.Drawing.Image.FromStream(stream))
                if (image.Width == size && image.Height == size) frames.Add(size, data);
        }
        if (frames.Count == 0) return;
        using (var buffer = new MemoryStream())
        using (var writer = new BinaryWriter(buffer))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)frames.Count);
            int offset = 6 + frames.Count * 16;
            foreach (var frame in frames)
            {
                byte dimension = (byte)(frame.Key % 256);
                writer.Write(dimension);
                writer.Write(dimension);
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(frame.Value.Length);
                writer.Write(offset);
                offset += frame.Value.Length;
            }
            foreach (var frame in frames) writer.Write(frame.Value);
            File.WriteAllBytes(output,buffer.ToArray());
        }
    }

    static void ShortcutIcons(string desktop)
    {
        try { PackageIcon(Directory.GetParent(Path.GetDirectoryName(desktop)).FullName, "Claude.ico"); }
        catch (Exception e) { Console.Error.WriteLine("Claude icon: " + e.Message); }
        try
        {
            const string query = @"$p=@(Get-AppxPackage -Name OpenAI.Codex -PackageTypeFilter Main | Where-Object {
                $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' -and !$_.IsDevelopmentMode -and $_.Status -eq 'Ok'
            })
            if ($p.Count -eq 1) { [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($p[0].InstallLocation)) }";
            string result = TransparentSession.Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(query)),15000,null);
            if (String.IsNullOrWhiteSpace(result)) return;
            string root = Encoding.Unicode.GetString(Convert.FromBase64String(result));
            string icon = Path.Combine(root, @"app\resources\chatgpt-app-dark.ico");
            if (!File.Exists(icon)) icon = Path.Combine(root, @"app\resources\icon-chatgpt.ico");
            if (File.Exists(icon)) File.Copy(icon, "Codex.ico", true);
            else PackageIcon(root, "Codex.ico");
        }
        catch (Exception e) { Console.Error.WriteLine("Codex icon: " + e.Message); }
    }

    public static int Main(string[] args)
    {
        try
        {
            string destination = Path.GetFullPath(args[0]);
            string desktop;
            try { desktop = DesktopUpdate.Registered(); }
            catch (Exception) { return 11; }
            ShortcutIcons(desktop);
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
