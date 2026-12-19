using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TernSetup
{
    internal static class Cleanup
    {
        const string Prefix = "Tern.AI/";
        const int NotFound = 1168;
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr entries);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredDelete(string target, int type, int flags);
        [DllImport("advapi32.dll")]
        static extern void CredFree(IntPtr entries);

        internal static bool OwnedTarget(string name)
        {
            Guid id;
            return name != null && name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name.Substring(Prefix.Length), "N", out id);
        }

        static List<string> Targets()
        {
            var names = new List<string>();
            int count;
            IntPtr entries;
            if (!CredEnumerate(Prefix + "*", 0, out count, out entries))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != NotFound) throw new Win32Exception(error);
                return names;
            }
            try
            {
                for (int i = 0; i < count; i++)
                {
                    // CREDENTIALW starts with DWORD Flags, DWORD Type, LPWSTR TargetName.
                    IntPtr entry = Marshal.ReadIntPtr(entries, i * IntPtr.Size);
                    if (Marshal.ReadInt32(entry, 4) != 1) continue;
                    string target = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 8));
                    if (OwnedTarget(target)) names.Add(target);
                }
            }
            finally { CredFree(entries); }
            return names;
        }

        internal static bool Running()
        {
            var processes = Process.GetProcessesByName("Tern");
            try { return processes.Length > 0; }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        internal static string Run()
        {
            var errors = new List<string>();
            try
            {
                if (Running()) return "Close all Tern windows and retry cleanup.";
                foreach (var target in Targets()) CredDelete(target, 1, 0);
                if (Targets().Count != 0) errors.Add("Saved AI credentials in Windows Credential Manager");
            }
            catch (Exception) { errors.Add("Windows Credential Manager"); }

            foreach (var kind in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
            {
                try
                {
                    var path = Environment.GetFolderPath(kind);
                    if (String.IsNullOrEmpty(path)) throw new IOException();
                    CleanRoot(Path.Combine(path, "Tern"), kind == Environment.SpecialFolder.ApplicationData);
                }
                catch (Exception) { errors.Add(kind == Environment.SpecialFolder.ApplicationData ? "Roaming settings or connection files" : "Local metadata, history or cache files"); }
            }
            return errors.Count == 0 ? null : String.Join("\n", errors);
        }

        static readonly string[] Settings = { "settings.json", "window-sizes.json", "ai-config.json", "ai-connections.json",
            "active-ai-connection.json", "integration-connections.json" };
        static readonly string[] State = { "recent.json", "session.json", "linked-images.json", "diagnostics.log" };
        static readonly string[] Folders = { "history", "index", "recovery", "workspace-contexts", "remote-cache", "browser-reading", "Distribution" };

        // Never accept a cleanup root from MSI properties or the selected installation directory.
        internal static void CleanRoot(string root, bool roaming)
        {
            try { CheckPath(root); }
            catch (DirectoryNotFoundException) { return; }
            catch (FileNotFoundException) { return; }
            var names = roaming ? Settings : State;
            var folders = roaming ? new[] { "explore-pending" } : Folders;
            foreach (var item in Directory.GetFileSystemEntries(root))
            {
                var name = Path.GetFileName(item);
                if (folders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    CleanTree(item, name.ToLowerInvariant());
                else if (names.Any(n => Regex.IsMatch(name, "^" + Regex.Escape(n) + @"(?:\.bak|\..+\.corrupt|\.tmp)?$", RegexOptions.IgnoreCase)))
                {
                    CheckPath(item);
                    File.Delete(item);
                }
                // User templates and unrelated files are documents, not installer data.
            }
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }

        static FileAttributes CheckPath(string path)
        {
            var flags = File.GetAttributes(path);
            if ((flags & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked data path");
            return flags;
        }

        static void CleanTree(string path, string kind)
        {
            CheckPath(path);
            foreach (var item in Directory.GetFileSystemEntries(path))
            {
                if ((CheckPath(item) & FileAttributes.Directory) != 0) CleanTree(item, kind);
                else
                {
                    string name = Path.GetFileName(item);
                    bool owned = kind == "browser-reading" || kind == "distribution" || kind == "remote-cache"
                        || (kind == "history" && (name.EndsWith(".json") || name == "identity.origin"))
                        || (kind == "index" && name.StartsWith("index-") && name.Contains(".db"))
                        || (kind == "recovery" && (name.EndsWith(".tern-recovery") || name.StartsWith(".recovery-gate-")))
                        || (kind == "workspace-contexts" && name.EndsWith(".json"))
                        || (kind == "explore-pending" && name.EndsWith(".bin"));
                    if (owned) File.Delete(item);
                }
            }
            Directory.Delete(path, false);
        }
    }
}
