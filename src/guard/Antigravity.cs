using System;
using System.IO;
using System.Linq;

namespace ClaudeGuard
{
    // Keep the service inventory deterministic. Do not target arbitrary Electron/Go helpers.
    internal static class Antigravity
    {
        static readonly string Root = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), @"Programs\antigravity");
        static readonly string[] Files = {
            "Antigravity.exe", @"resources\bin\language_server.exe",
            @"resources\bin\agy-desktop-helper.exe", @"resources\bin\agy-desktop-rtc.exe"
        };
        internal static readonly string[] Paths = Files.Select(f => Path.Combine(Root, f)).ToArray();
        internal static string Desktop { get { return Paths[0]; } }
        internal static bool Contains(string path) { return Paths.Contains(path, StringComparer.OrdinalIgnoreCase); }

        // Repeat validation in the elevated firewall script under its own user identity.
        internal static string Inventory(bool optional)
        {
            return @"
$ag=[IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'),'Programs\antigravity')
if ([IO.File]::Exists($ag+'\Antigravity.exe')) {
 foreach($p in $ag,($ag+'\resources'),($ag+'\resources\bin')){
  if ([IO.File]::GetAttributes($p) -band 1024){exit 24}
 }
 foreach($f in '" + String.Join("','",Files) + @"'){
  $target=[IO.Path]::Combine($ag,$f)
  if(![IO.File]::Exists($target) -or ([IO.File]::GetAttributes($target) -band 1024)){exit 24}
  $sig=Get-AuthenticodeSignature -LiteralPath $target
  if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike 'CN=Google LLC, O=Google LLC,*'){exit 24}
  $extra+=$target
 }
}" + (optional ? "" : "else{exit 24}") + "\n";
        }
    }
}
