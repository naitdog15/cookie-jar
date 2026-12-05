using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace RbxMulti
{
    /// <summary>
    /// OS boundary for the repair. Writes only HKCU and folders directly inside a Roblox Versions root. HKEY_LOCAL_MACHINE is read-only here: no HKLM write or delete method exists. Tests replace every member.
    /// </summary>
    internal class RobloxRepairEnvironment
    {
        internal virtual string LocalVersionsRoot
        {
            get
            {
                string r = RobloxLocator.GetLocalRobloxRoot();
                return r == null ? null : Path.Combine(r, "Versions");
            }
        }

        /// <summary>Distinct Program Files and Program Files (x86) Roblox Versions roots. Paths may not exist.</summary>
        internal virtual List<string> ProgramFilesVersionsRoots
        {
            get
            {
                List<string> roots = new List<string>();
                AddVersionsRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                AddVersionsRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
                return roots;
            }
        }

        private static void AddVersionsRoot(List<string> roots, string baseFolder)
        {
            if (string.IsNullOrEmpty(baseFolder)) return;
            string p = Path.Combine(baseFolder, "Roblox", "Versions");
            foreach (string r in roots)
                if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return;
            roots.Add(p);
        }

        internal virtual string BackupRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxMultiLauncher", "backups"); }
        }

        internal virtual DateTime Now { get { return DateTime.Now; } }

        internal virtual bool HkcuKeyExists(string subKey)
        {
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey k = b.OpenSubKey(subKey))
                {
                    return k != null;
                }
            }
            catch (Exception) { return false; }
        }

        internal virtual string ReadHkcuValue(string subKey, string name)
        {
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey k = b.OpenSubKey(subKey))
                {
                    return k == null ? null : k.GetValue(name) as string;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>Read-only HKLM value. Null on a missing key, missing value or error.</summary>
        internal virtual string ReadHklmValue(RegistryView view, string subKey, string name)
        {
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey k = b.OpenSubKey(subKey))
                {
                    return k == null ? null : k.GetValue(name) as string;
                }
            }
            catch (Exception) { return null; }
        }

        internal virtual bool ExportHkcuKey(string subKey, string regFile, out string error)
        {
            error = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"),
                    "export \"HKCU\\" + subKey + "\" \"" + regFile + "\" /y");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) { error = "reg.exe did not start"; return false; }
                    // Drain output so a full pipe cannot block reg.exe.
                    p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000))
                    {
                        error = "reg.exe timed out";
                        return false;
                    }
                    if (p.ExitCode != 0 || !File.Exists(regFile))
                    {
                        error = "reg.exe exit code " + p.ExitCode + (string.IsNullOrEmpty(stderr) ? "" : ": " + stderr.Trim());
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal virtual bool DeleteHkcuKeyTree(string subKey, out string error)
        {
            error = null;
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                {
                    b.DeleteSubKeyTree(subKey, false);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Image paths of running RobloxPlayerBeta.exe and RobloxPlayerInstaller.exe. A null entry means a
        /// process whose path could not be read.
        /// </summary>
        internal virtual List<string> RunningRobloxImagePaths()
        {
            List<string> paths = new List<string>();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT ProcessId, ExecutablePath FROM Win32_Process WHERE Name='RobloxPlayerBeta.exe' OR Name='RobloxPlayerInstaller.exe'"))
                using (ManagementObjectCollection rows = s.Get())
                {
                    foreach (ManagementBaseObject row in rows)
                    {
                        paths.Add(row["ExecutablePath"] as string);
                        row.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                paths.Clear();
                paths.Add(null);
            }
            return paths;
        }

        /// <summary>Full paths of direct child directories of root whose name starts with "version-". Never recurses.</summary>
        internal virtual List<string> ListVersionFolders(string root)
        {
            List<string> result = new List<string>();
            try
            {
                if (root == null || !Directory.Exists(root)) return result;
                foreach (string d in Directory.GetDirectories(root))
                {
                    if (Path.GetFileName(d).StartsWith("version-", StringComparison.OrdinalIgnoreCase)) result.Add(d);
                }
            }
            catch (Exception)
            {
                result.Clear();
            }
            return result;
        }

        internal virtual bool FileExists(string p) { return File.Exists(p); }

        /// <summary>Sum of file sizes under p, without descending into reparse-point directories. -1 on any error.</summary>
        internal virtual long DirectorySizeBytes(string p)
        {
            try { return SumFileBytes(p); }
            catch (Exception) { return -1; }
        }

        private static long SumFileBytes(string dir)
        {
            long total = 0;
            foreach (string f in Directory.GetFiles(dir)) total += new FileInfo(f).Length;
            foreach (string sub in Directory.GetDirectories(dir))
            {
                if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                total += SumFileBytes(sub);
            }
            return total;
        }

        internal virtual bool DirectoryExists(string p) { return Directory.Exists(p); }
        internal virtual bool IsReparsePoint(string p) { return (new DirectoryInfo(p).Attributes & FileAttributes.ReparsePoint) != 0; }

        /// <summary>Deletes p recursively. If a read-only file blocks it, clears read-only flags once and retries.</summary>
        internal virtual void DeleteDirectory(string p)
        {
            try
            {
                Directory.Delete(p, true);
            }
            catch (UnauthorizedAccessException)
            {
                ClearReadOnly(p);
                Directory.Delete(p, true);
            }
            catch (IOException)
            {
                ClearReadOnly(p);
                Directory.Delete(p, true);
            }
        }

        private static void ClearReadOnly(string dir)
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                try
                {
                    File.SetAttributes(f, File.GetAttributes(f) & ~FileAttributes.ReadOnly);
                }
                catch (Exception) { }
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                ClearReadOnly(sub);
            }
        }

        internal virtual void CreateDirectory(string p) { Directory.CreateDirectory(p); }
    }

    public sealed class StaleRobloxCopy
    {
        public string Folder;          // full path; null for a keys-only item (broken HKCU link)
        public string Location;        // "per-user" or "Program Files"; "registry" for a keys-only item
        public string PlayerExe;       // Folder\RobloxPlayerBeta.exe when it exists, else null
        public Version StaleVersion;   // from the matching candidate; null when there is no exe
        public long SizeBytes;         // -1 unknown, 0 for keys-only
        public string Reason;          // "unused copy", "old per-user link target", "broken per-user link"
        public List<string> HkcuKeys = new List<string>();  // subset of RobloxRepair.CandidateKeys, relative to HKCU
    }

    public sealed class RobloxCopyAudit
    {
        public List<string> Warnings = new List<string>();        // non-empty => yellow Warning banner
        public List<string> Notes = new List<string>();           // log-only lines, never shown as a warning
        public List<StaleRobloxCopy> Removable = new List<StaleRobloxCopy>();
        public string KeptExe; public Version KeptVersion;        // the copy Cookie Jar launches
        public List<string> KeptRegisteredFolders = new List<string>(); // folders HKLM registers (shown as kept in the dialog)
    }

    public enum RepairOutcome { Removed, PartiallyRemoved, Refused, Failed }

    internal static class RobloxRepair
    {
        internal static readonly string[] CandidateKeys = new string[] {
            "Software\\Classes\\roblox-player", "Software\\Classes\\roblox", "Software\\ROBLOX Corporation\\Environments\\roblox-player" };

        private const string VersionPrefix = "version-";
        private const string HklmPlayerCommand = "Software\\Classes\\roblox-player\\shell\\open\\command";
        private const string HklmRobloxCommand = "Software\\Classes\\roblox\\shell\\open\\command";
        private const string HklmEnvironment = "Software\\ROBLOX Corporation\\Environments\\roblox-player";

        private sealed class StaleFolder
        {
            public string Folder;
            public List<string> Keys = new List<string>();
        }

        internal static RobloxCopyAudit Audit(RobloxRepairEnvironment env, List<PlayerCandidate> candidates)
        {
            RobloxCopyAudit audit = new RobloxCopyAudit();
            try
            {
                if (env == null || candidates == null) return audit;

                // 1. The copy Cookie Jar launches.
                PlayerCandidate chosen = null;
                foreach (PlayerCandidate c in candidates)
                    if (c != null && (chosen == null || RobloxLocator.CompareCandidates(c, chosen) > 0)) chosen = c;
                if (chosen == null) return audit;
                audit.KeptExe = chosen.ExePath;
                audit.KeptVersion = chosen.Version;
                string chosenName = FolderName(chosen.ExePath);

                // 2. Protected folder names.
                HashSet<string> protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> hklmNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<string> hklmExes = new List<string>();
                if (chosenName != null) protectedNames.Add(chosenName);
                foreach (PlayerCandidate c in candidates)
                {
                    try
                    {
                        if (c == null || c.Version == null || RobloxLocator.CompareRobloxVersions(c.Version, chosen.Version) < 0) continue;
                        string n = FolderName(c.ExePath);
                        if (n != null) protectedNames.Add(n);
                    }
                    catch (Exception) { }
                }
                foreach (RegistryView view in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        ProtectRegistered(env, view, HklmPlayerCommand, null, audit, protectedNames, hklmNames, hklmExes);
                        ProtectRegistered(env, view, HklmRobloxCommand, null, audit, protectedNames, hklmNames, hklmExes);
                        ProtectRegistered(env, view, HklmEnvironment, "clientExe", audit, protectedNames, hklmNames, hklmExes);
                        ProtectRegistered(env, view, HklmEnvironment, null, audit, protectedNames, hklmNames, hklmExes);
                        string version = env.ReadHklmValue(view, HklmEnvironment, "version");
                        if (version != null && version.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            protectedNames.Add(version);
                            hklmNames.Add(version);
                        }
                    }
                    catch (Exception) { }
                }
                try
                {
                    List<string> running = env.RunningRobloxImagePaths();
                    if (running != null)
                        foreach (string p in running)
                        {
                            string n = FolderName(p);
                            if (n != null) { protectedNames.Add(n); runningNames.Add(n); }
                        }
                }
                catch (Exception) { }

                // 3. HKCU links: stale, dangling or current.
                Dictionary<string, StaleFolder> staleFolders = new Dictionary<string, StaleFolder>(StringComparer.OrdinalIgnoreCase);
                List<string> dangling = new List<string>();
                Dictionary<string, string> danglingTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in CandidateKeys)
                {
                    try
                    {
                        if (!env.HkcuKeyExists(key)) continue;
                        string target = FirstLinkTarget(env, key);
                        string folder = null;
                        if (target != null) folder = Path.GetDirectoryName(Path.GetFullPath(target));
                        if (target == null || (!env.FileExists(target) && (folder == null || !env.DirectoryExists(folder))))
                        {
                            dangling.Add(key);
                            danglingTargets[key] = target;
                            continue;
                        }
                        string folderName = Path.GetFileName(folder);
                        if (protectedNames.Contains(folderName)) continue; // current link: harmless
                        string folderKey = NormDir(folder);
                        if (staleFolders.ContainsKey(folderKey)) continue;

                        PlayerCandidate match = FindCandidate(candidates, target);
                        if (match != null && match.Version != null && RobloxLocator.CompareRobloxVersions(match.Version, chosen.Version) < 0)
                        {
                            StaleFolder sf = new StaleFolder();
                            sf.Folder = folder;
                            foreach (string k in CandidateKeys)
                                if (KeyPointsInto(env, k, folder)) sf.Keys.Add(k);
                            staleFolders[folderKey] = sf;
                            audit.Warnings.Add("Roblox's per-user link still opens an older copy: " + target + " (" + match.VersionText
                                + "). Browser Play buttons start that copy, then Roblox updates itself, and that update can stop extra Roblox windows from opening. Cookie Jar launches "
                                + chosen.ExePath + " (" + chosen.VersionText + "). Use \"Remove old Roblox copies\" to delete the old copy and its link.");
                        }
                        else
                        {
                            protectedNames.Add(folderName);
                        }
                    }
                    catch (Exception) { }
                }

                // 4. Folders in the per-user and Program Files Versions roots.
                List<KeyValuePair<string, string>> roots = new List<KeyValuePair<string, string>>();
                roots.Add(new KeyValuePair<string, string>(env.LocalVersionsRoot, "per-user"));
                try
                {
                    List<string> pf = env.ProgramFilesVersionsRoots;
                    if (pf != null)
                        foreach (string r in pf) roots.Add(new KeyValuePair<string, string>(r, "Program Files"));
                }
                catch (Exception) { }

                foreach (KeyValuePair<string, string> root in roots)
                {
                    List<string> folders;
                    try { folders = env.ListVersionFolders(root.Key) ?? new List<string>(); }
                    catch (Exception) { folders = new List<string>(); }
                    folders.Sort(delegate(string a, string b) { return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase); });

                    foreach (string f in folders)
                    {
                        try
                        {
                            string name = Path.GetFileName(f);
                            StaleFolder stale;
                            bool isStale = staleFolders.TryGetValue(NormDir(f), out stale);
                            if (hklmNames.Contains(name) || runningNames.Contains(name)) continue;
                            if (!isStale && protectedNames.Contains(name)) continue;
                            if (env.IsReparsePoint(f)) continue;

                            string exe = Path.Combine(f, "RobloxPlayerBeta.exe");
                            string playerExe = null;
                            Version staleVersion = null;
                            if (env.FileExists(exe))
                            {
                                PlayerCandidate cand = FindCandidate(candidates, exe);
                                if (cand == null || cand.Version == null) continue;
                                playerExe = exe;
                                staleVersion = cand.Version;
                            }
                            else if (env.DirectorySizeBytes(f) != 0)
                            {
                                // No player exe: only an empty leftover folder is removable. Anything else (for example Roblox Studio) is left alone.
                                continue;
                            }

                            StaleRobloxCopy item = new StaleRobloxCopy();
                            item.Folder = f;
                            item.Location = root.Value;
                            item.PlayerExe = playerExe;
                            item.StaleVersion = staleVersion;
                            item.SizeBytes = env.DirectorySizeBytes(f);
                            item.Reason = isStale ? "old per-user link target" : "unused copy";
                            foreach (string key in CandidateKeys)
                                if (KeyPointsInto(env, key, f)) item.HkcuKeys.Add(key);
                            audit.Removable.Add(item);
                        }
                        catch (Exception) { }
                    }
                }

                // 5. Dangling keys not attached to a folder item become one keys-only item.
                List<string> orphans = new List<string>();
                foreach (string key in dangling)
                {
                    if (!IsAttached(audit.Removable, key)) orphans.Add(key);
                    string target = danglingTargets[key];
                    audit.Warnings.Add("Roblox's per-user link HKEY_CURRENT_USER\\" + key + " points to " + (target ?? "nothing")
                        + ", which no longer exists, so browser Play buttons cannot start Roblox. Use \"Remove old Roblox copies\" to remove the broken link (a .reg backup is saved first).");
                }
                if (orphans.Count > 0)
                {
                    StaleRobloxCopy keysOnly = new StaleRobloxCopy();
                    keysOnly.Folder = null;
                    keysOnly.Location = "registry";
                    keysOnly.PlayerExe = null;
                    keysOnly.StaleVersion = null;
                    keysOnly.SizeBytes = 0;
                    keysOnly.Reason = "broken per-user link";
                    keysOnly.HkcuKeys = orphans;
                    audit.Removable.Add(keysOnly);
                }

                // 6. Notes (log only).
                try
                {
                    foreach (string p in hklmExes)
                    {
                        if (!env.FileExists(p) || string.Equals(FolderName(p), chosenName, StringComparison.OrdinalIgnoreCase)) continue;
                        PlayerCandidate reg = FindCandidate(candidates, p);
                        audit.Notes.Add("Roblox registers " + p + " (" + (reg == null ? "unknown" : reg.VersionText) + ") for this PC, while Cookie Jar launches "
                            + chosen.ExePath + " (" + chosen.VersionText + "). This is normal when Roblox gives accounts different test builds (channels); nothing needs fixing, and Cookie Jar will not remove the registered copy.");
                        break;
                    }
                }
                catch (Exception) { }
                try
                {
                    int n = 0;
                    long bytes = 0;
                    foreach (StaleRobloxCopy r in audit.Removable)
                    {
                        if (r.Reason != "unused copy") continue;
                        n++;
                        if (r.SizeBytes > 0) bytes += r.SizeBytes;
                    }
                    if (n > 0)
                    {
                        long mb = (long)Math.Round(bytes / 1048576.0);
                        audit.Notes.Add("Cookie Jar found " + n.ToString(CultureInfo.InvariantCulture) + " unused Roblox " + (n == 1 ? "copy" : "copies")
                            + " (about " + mb.ToString(CultureInfo.InvariantCulture) + " MB) that Roblox and Cookie Jar no longer use. Removing them is optional and frees disk space.");
                    }
                }
                catch (Exception) { }
            }
            catch (Exception)
            {
                // Never throws: an unreadable step leaves the audit with what it found so far.
            }
            return audit;
        }

        /// <summary>Reads a registered HKLM path. Protects its folder when that folder is a version-* folder.</summary>
        private static void ProtectRegistered(RobloxRepairEnvironment env, RegistryView view, string subKey, string valueName,
            RobloxCopyAudit audit, HashSet<string> protectedNames, HashSet<string> hklmNames, List<string> hklmExes)
        {
            string path = ParseCommandPath(env.ReadHklmValue(view, subKey, valueName));
            if (string.IsNullOrEmpty(path)) return;
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full);
            if (dir == null) return;
            string name = Path.GetFileName(dir);
            if (!name.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase)) return;
            protectedNames.Add(name);
            hklmNames.Add(name);
            if (!ContainsOrdinalIgnoreCase(audit.KeptRegisteredFolders, dir)) audit.KeptRegisteredFolders.Add(dir);
            if (!ContainsOrdinalIgnoreCase(hklmExes, full)) hklmExes.Add(full);
        }

        private static string ParseCommandPath(string command)
        {
            return RobloxLocator.ParseCommandPath(command);
        }

        /// <summary>The first non-empty target of a CandidateKeys link, read exactly as KeyPointsInto reads it.</summary>
        private static string FirstLinkTarget(RobloxRepairEnvironment env, string key)
        {
            List<string> values = new List<string>();
            if (key.StartsWith("Software\\Classes\\", StringComparison.OrdinalIgnoreCase))
            {
                values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key + "\\shell\\open\\command", null)));
            }
            else
            {
                values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key, "clientExe")));
                values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key, null)));
            }
            foreach (string v in values)
                if (!string.IsNullOrEmpty(v)) return v;
            return null;
        }

        private static PlayerCandidate FindCandidate(List<PlayerCandidate> candidates, string exePath)
        {
            try
            {
                string want = Path.GetFullPath(exePath);
                foreach (PlayerCandidate c in candidates)
                {
                    if (c == null || c.ExePath == null) continue;
                    if (string.Equals(Path.GetFullPath(c.ExePath), want, StringComparison.OrdinalIgnoreCase)) return c;
                }
            }
            catch (Exception) { }
            return null;
        }

        private static string FolderName(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            string dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
            return dir == null ? null : Path.GetFileName(dir);
        }

        private static string NormDir(string p)
        {
            return Path.GetFullPath(p).TrimEnd('\\');
        }

        private static bool IsAttached(List<StaleRobloxCopy> items, string key)
        {
            foreach (StaleRobloxCopy item in items)
                if (ContainsOrdinalIgnoreCase(item.HkcuKeys, key)) return true;
            return false;
        }

        private static bool ContainsOrdinalIgnoreCase(List<string> list, string value)
        {
            foreach (string s in list)
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsCandidateKey(string key)
        {
            return ContainsOrdinalIgnoreCase(new List<string>(CandidateKeys), key);
        }

        internal static bool KeyPointsInto(RobloxRepairEnvironment env, string key, string folder)
        {
            try
            {
                if (!env.HkcuKeyExists(key)) return false;
                List<string> values = new List<string>();
                if (key.StartsWith("Software\\Classes\\", StringComparison.OrdinalIgnoreCase))
                {
                    values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key + "\\shell\\open\\command", null)));
                }
                else
                {
                    values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key, "clientExe")));
                    values.Add(RobloxLocator.ParseCommandPath(env.ReadHkcuValue(key, null)));
                }
                string prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
                foreach (string v in values)
                {
                    if (string.IsNullOrEmpty(v)) continue;
                    if (Path.GetFullPath(v).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsDirectChildOfRoot(RobloxRepairEnvironment env, string folder)
        {
            try
            {
                string rootText = env.LocalVersionsRoot;
                if (rootText == null || string.IsNullOrEmpty(folder)) return false;
                string full = Path.GetFullPath(folder).TrimEnd('\\');
                string parent = Path.GetFullPath(Path.GetDirectoryName(full)).TrimEnd('\\');
                string root = Path.GetFullPath(rootText).TrimEnd('\\');
                return string.Equals(parent, root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True when folder sits directly inside the per-user or a Program Files Versions root.</summary>
        internal static bool IsDirectChildOfAllowedRoot(RobloxRepairEnvironment env, string folder, out string location)
        {
            location = null;
            try
            {
                if (env == null || string.IsNullOrEmpty(folder)) return false;
                string full = Path.GetFullPath(folder).TrimEnd('\\');
                string parent = Path.GetFullPath(Path.GetDirectoryName(full)).TrimEnd('\\');
                if (env.LocalVersionsRoot != null
                    && string.Equals(parent, Path.GetFullPath(env.LocalVersionsRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    location = "per-user";
                    return true;
                }
                foreach (string r in env.ProgramFilesVersionsRoots)
                {
                    if (r != null && string.Equals(parent, Path.GetFullPath(r).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        location = "Program Files";
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                location = null;
                return false;
            }
        }

        private static RepairOutcome Refuse(string reason, out string report, out string backupFolder)
        {
            report = "Refused: " + reason;
            backupFolder = null;
            return RepairOutcome.Refused;
        }

        private const string NoLongerQualifies = "it is now in use by Roblox or Cookie Jar, or no longer qualifies";

        /// <summary>Finds the fresh audit item that matches a requested item (keys-only items match keys-only items).</summary>
        private static StaleRobloxCopy FindFresh(RobloxCopyAudit fresh, StaleRobloxCopy item)
        {
            try
            {
                foreach (StaleRobloxCopy f in fresh.Removable)
                {
                    if (item.Folder == null)
                    {
                        if (f.Folder == null) return f;
                    }
                    else if (f.Folder != null && string.Equals(NormDir(f.Folder), NormDir(item.Folder), StringComparison.OrdinalIgnoreCase))
                    {
                        return f;
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Returns the refusal reason for a fresh item, or null when it may be removed.</summary>
        private static string CheckItem(RobloxRepairEnvironment env, StaleRobloxCopy m, List<string> images)
        {
            if (m.Folder != null)
            {
                string location;
                if (!IsDirectChildOfAllowedRoot(env, m.Folder, out location)) return "not directly inside a Roblox Versions folder";
                if (!Path.GetFileName(m.Folder).StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase)) return "not a version-* folder";
                if (!env.DirectoryExists(m.Folder)) return "does not exist";
                if (env.IsReparsePoint(m.Folder)) return "is a link, not a normal folder";
                string prefix = NormDir(m.Folder) + "\\";
                foreach (string p in images)
                {
                    if (p != null && Path.GetFullPath(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return p + " is running from that folder";
                }
            }
            foreach (string key in m.HkcuKeys)
            {
                if (!IsCandidateKey(key)) return "registry key " + key + " is not one Cookie Jar may remove";
            }
            return null;
        }

        internal static RepairOutcome Execute(RobloxRepairEnvironment env, List<StaleRobloxCopy> items, List<PlayerCandidate> freshCandidates, out string report, out string backupFolder)
        {
            report = null;
            backupFolder = null;
            try
            {
                // A. Plan must be present.
                if (env == null || items == null || freshCandidates == null || items.Count == 0)
                    return Refuse("the removal plan is empty", out report, out backupFolder);

                // B. Nothing unknown and no installer may be running. Cookie Jar never ends a process.
                List<string> images = env.RunningRobloxImagePaths() ?? new List<string>();
                foreach (string p in images)
                {
                    if (p == null)
                        return Refuse("a Roblox process is running whose location could not be checked; close Roblox and the Roblox installer first", out report, out backupFolder);
                }
                foreach (string p in images)
                {
                    if (string.Equals(Path.GetFileName(p), "RobloxPlayerInstaller.exe", StringComparison.OrdinalIgnoreCase))
                        return Refuse("the Roblox installer is running (" + p + "); wait for it to finish. Cookie Jar never ends the installer", out report, out backupFolder);
                }

                // C. Re-audit and keep only items that still qualify, using the fresh keys.
                RobloxCopyAudit fresh = Audit(env, freshCandidates);
                List<StaleRobloxCopy> survivors = new List<StaleRobloxCopy>();
                List<string> refusals = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (StaleRobloxCopy item in items)
                {
                    string label = item == null || item.Folder == null ? "Per-user link" : item.Folder;
                    StaleRobloxCopy match = item == null ? null : FindFresh(fresh, item);
                    if (match == null)
                    {
                        refusals.Add(label + ": refused: " + NoLongerQualifies);
                        continue;
                    }
                    string reason = CheckItem(env, match, images);
                    if (reason != null)
                    {
                        refusals.Add(label + ": refused: " + reason);
                        continue;
                    }
                    string id = match.Folder == null ? "registry" : NormDir(match.Folder);
                    if (seen.Contains(id)) continue;
                    seen.Add(id);
                    survivors.Add(match);
                }
                if (survivors.Count == 0)
                {
                    report = string.Join(Environment.NewLine, refusals.ToArray());
                    return RepairOutcome.Refused;
                }

                // D. Keys that exist, backed up before anything is deleted.
                List<string> keys = new List<string>();
                foreach (StaleRobloxCopy s in survivors)
                    foreach (string k in s.HkcuKeys)
                        if (!ContainsOrdinalIgnoreCase(keys, k) && env.HkcuKeyExists(k)) keys.Add(k);

                string backup = null;
                if (keys.Count > 0)
                {
                    backup = Path.Combine(env.BackupRoot, env.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                    env.CreateDirectory(backup);
                    backupFolder = backup;
                    for (int i = 0; i < keys.Count; i++)
                    {
                        string file = Path.Combine(backup, (i + 1).ToString(CultureInfo.InvariantCulture) + "-" + keys[i].Replace('\\', '_').Replace(' ', '_') + ".reg");
                        string err;
                        if (!env.ExportHkcuKey(keys[i], file, out err))
                        {
                            report = "Backup of HKEY_CURRENT_USER\\" + keys[i] + " failed (" + err + "); nothing was deleted";
                            return RepairOutcome.Failed;
                        }
                    }
                }

                // E. Delete the keys, then the folders.
                StringBuilder sb = new StringBuilder();
                int worked = 0, failed = 0;
                foreach (string key in keys)
                {
                    string err;
                    if (env.DeleteHkcuKeyTree(key, out err)) { worked++; sb.AppendLine("HKEY_CURRENT_USER\\" + key + ": removed"); }
                    else { failed++; sb.AppendLine("HKEY_CURRENT_USER\\" + key + ": failed: " + err); }
                }
                foreach (StaleRobloxCopy s in survivors)
                {
                    if (s.Folder == null) continue;
                    try
                    {
                        env.DeleteDirectory(s.Folder);
                        worked++;
                        sb.AppendLine(s.Folder + ": removed");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        sb.AppendLine(s.Folder + ": failed: " + ex.Message);
                    }
                }
                foreach (string line in refusals) sb.AppendLine(line);
                sb.Append(backup != null ? "Backup: " + backup : "No registry keys were changed.");
                report = sb.ToString();

                bool problem = failed > 0 || refusals.Count > 0;
                if (!problem) return RepairOutcome.Removed;
                if (worked > 0) return RepairOutcome.PartiallyRemoved;
                return failed > 0 ? RepairOutcome.Failed : RepairOutcome.Refused;
            }
            catch (Exception ex)
            {
                report = "Failed: " + ex.Message;
                return RepairOutcome.Failed;
            }
        }
    }
}
