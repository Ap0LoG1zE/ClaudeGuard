using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace ClaudeGuard
{
    // Claude Code has no package identity, so only path rules cover it. New builds
    // inherit a deny-execute entry and stay unusable until their rules are verified.
    // The entry lives on disk and keeps working while Guard is not running.
    internal static class CodeGate
    {
        const AccessControlSections Dacl = AccessControlSections.Access;
        const FileSystemRights Execute = FileSystemRights.ExecuteFile;
        static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        static SecurityIdentifier User()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return identity.User;
        }

        static FileSystemAccessRule FolderRule()
        {
            return new FileSystemAccessRule(Everyone, Execute, InheritanceFlags.ObjectInherit,
                PropagationFlags.InheritOnly, AccessControlType.Deny);
        }
        static FileSystemAccessRule HoldRule() { return new FileSystemAccessRule(Everyone, Execute, AccessControlType.Deny); }
        static FileSystemAccessRule AllowRule() { return new FileSystemAccessRule(User(), FileSystemRights.ReadAndExecute, AccessControlType.Allow); }

        static IEnumerable<FileSystemAccessRule> Entries(FileSystemSecurity security, bool inherited)
        {
            return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(r => r.IsInherited == inherited);
        }

        static bool Denies(FileSystemAccessRule rule)
        {
            return rule.AccessControlType == AccessControlType.Deny && rule.IdentityReference.Equals(Everyone) &&
                (rule.FileSystemRights & Execute) != 0;
        }

        static bool Redirected(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

        internal static bool Wanted(TransparentConfig cfg)
        {
            return DesktopUpdate.IsManaged(cfg.Desktop) && (cfg.ProtectClaudeCode || cfg.AutoClaudeCode);
        }

        // Same layout as the signed inventory: version\12 hex digits\claude.exe.
        internal static string[] Builds(string root)
        {
            var result = new List<string>();
            if (!Directory.Exists(root)) return result.ToArray();
            try
            {
                foreach (string version in Directory.GetDirectories(root))
                {
                    if (!Regex.IsMatch(Path.GetFileName(version), @"\A[0-9]+(\.[0-9]+){2,3}\z") || Redirected(version)) continue;
                    foreach (string folder in Directory.GetDirectories(version))
                    {
                        string exe = Path.Combine(folder, "claude.exe");
                        if (Regex.IsMatch(Path.GetFileName(folder), @"\A[0-9a-fA-F]{12}\z") && !Redirected(folder) && File.Exists(exe))
                            result.Add(exe);
                    }
                }
            }
            catch (DirectoryNotFoundException) { } // The updater may prune old builds while we enumerate.
            catch (FileNotFoundException) { }
            return result.ToArray();
        }

        internal static bool Blocked(string file)
        {
            var security = File.GetAccessControl(file, Dacl);
            if (Entries(security, false).Any(Denies)) return true;
            // An explicit allow is evaluated before an inherited deny.
            return Entries(security, true).Any(Denies) && !Entries(security, false).Any(r =>
                r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & Execute) != 0);
        }

        static void Hold(string file)
        {
            var security = File.GetAccessControl(file, Dacl);
            security.AddAccessRule(HoldRule());
            File.SetAccessControl(file, security);
        }

        static void Allow(string file)
        {
            var security = File.GetAccessControl(file, Dacl);
            security.RemoveAccessRule(HoldRule());
            security.AddAccessRule(AllowRule());
            File.SetAccessControl(file, security);
            if (Blocked(file)) throw new InvalidDataException("无法放行已核验的 Claude Code。");
        }

        // Call only after the locks, WFP filters and proxy have been verified for these paths.
        internal static void Apply(string root, string[] approved)
        {
            if (!Directory.Exists(root)) return;
            if (Redirected(root)) throw new InvalidDataException("Claude Code 目录不能是链接。");
            string prefix = root.TrimEnd('\\') + "\\";
            // Approve first: adding the folder entry reaches existing files immediately.
            foreach (string file in approved.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                var security = File.GetAccessControl(file, Dacl);
                if (Entries(security, false).Any(Denies) || !Entries(security, false).Any(r =>
                    r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(User()) &&
                    (r.FileSystemRights & Execute) != 0)) Allow(file);
            }
            if (Gated(root)) return;
            var folder = Directory.GetAccessControl(root, Dacl);
            folder.AddAccessRule(FolderRule());
            Directory.SetAccessControl(root, folder);
            if (!Gated(root)) throw new InvalidDataException("无法限制新版 Claude Code 运行。");
            GuardLog.Write("Code gate installed.");
        }

        internal static bool Gated(string root)
        {
            return Entries(Directory.GetAccessControl(root, Dacl), false).Any(r => Denies(r) &&
                (r.InheritanceFlags & InheritanceFlags.ObjectInherit) != 0);
        }

        // Files renamed into the folder keep their old permissions. Hold them, and pause
        // anything that started first. Returns true once a finished build needs verification.
        internal static bool Scan(string root, string[] approved, Action<string> pause)
        {
            bool ready = false;
            foreach (string file in Builds(root).Where(p => !approved.Contains(p, StringComparer.OrdinalIgnoreCase)))
            {
                try
                {
                    if (!Blocked(file))
                    {
                        Hold(file);
                        GuardLog.Write("Code gate held an unverified build.");
                        pause(file);
                    }
                    ready |= Complete(file);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return ready;
        }

        static bool Complete(string file)
        {
            if (File.Exists(Path.Combine(Path.GetDirectoryName(file), ".verified"))) return true;
            var info = new FileInfo(file);
            return info.Length > 0 && DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromSeconds(10) &&
                DateTime.UtcNow - info.CreationTimeUtc > TimeSpan.FromSeconds(10);
        }

        internal static bool Pending(TransparentConfig cfg)
        {
            return Wanted(cfg) && Scan(CodexPackage.Code, cfg.ExtraPaths, file =>
                ClientPause.Change(TransparentDesktop.Root, new[] { file }, true));
        }

        // Used while handling a failed session; an unreadable folder falls back to the normal retry.
        internal static bool RefreshNeeded(TransparentConfig cfg)
        {
            try { return Pending(cfg); }
            catch (Exception e) { GuardLog.Write("Code gate scan failed: " + e.GetType().Name); return false; }
        }

        internal static void Sync(TransparentConfig cfg)
        {
            if (Wanted(cfg)) Apply(CodexPackage.Code, cfg.ExtraPaths);
            else Remove(CodexPackage.Code);
        }

        internal static void Remove(string root)
        {
            if (!Directory.Exists(root) || Redirected(root)) return;
            if (Gated(root))
            {
                var folder = Directory.GetAccessControl(root, Dacl);
                folder.RemoveAccessRule(FolderRule());
                Directory.SetAccessControl(root, folder);
                GuardLog.Write("Code gate removed.");
            }
            foreach (string file in Builds(root))
            {
                var security = File.GetAccessControl(file, Dacl);
                if (!Entries(security, false).Any(Denies)) continue;
                security.RemoveAccessRule(HoldRule());
                File.SetAccessControl(file, security);
            }
        }

        internal static int Command()
        {
            try { Remove(CodexPackage.Code); return 0; }
            catch (Exception e) { GuardLog.Write("Code gate removal failed: " + e.GetType().Name); return 1; }
        }
    }
}
