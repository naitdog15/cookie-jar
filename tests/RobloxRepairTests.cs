using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace RbxMulti
{
    // Fake registry and temp folders under the test exe only. Never touches the real registry, the real
    // C:\Program Files or %LOCALAPPDATA%\Roblox: every root and every HKLM read is replaced by the fake.
    internal static class RobloxRepairTests
    {
        private static readonly Version Stale = new Version(0, 746, 0, 7461267);
        private static readonly Version Newest = new Version(0, 747, 0, 7471481);

        private sealed class FakeRepairEnvironment : RobloxRepairEnvironment
        {
            internal string Root;
            internal readonly Dictionary<string, Dictionary<string, string>> Hkcu =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, Dictionary<string, string>> HklmRegistry =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<string> Deleted = new List<string>();
            internal readonly HashSet<string> FailExport = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal List<string> Running = new List<string>();
            internal string ReparsePath;

            internal override string LocalVersionsRoot { get { return Path.Combine(Root, "Local", "Roblox", "Versions"); } }

            internal override List<string> ProgramFilesVersionsRoots
            {
                get
                {
                    return new List<string> { Path.Combine(Root, "PF", "Roblox", "Versions"), Path.Combine(Root, "PF86", "Roblox", "Versions") };
                }
            }

            internal override string BackupRoot { get { return Path.Combine(Root, "backups"); } }
            internal override DateTime Now { get { return new DateTime(2026, 11, 15, 15, 0, 0); } }

            internal override bool HkcuKeyExists(string subKey) { return Hkcu.ContainsKey(subKey); }

            internal override string ReadHkcuValue(string subKey, string name)
            {
                Dictionary<string, string> values;
                string v;
                if (!Hkcu.TryGetValue(subKey, out values)) return null;
                return values.TryGetValue(name ?? "", out v) ? v : null;
            }

            internal override string ReadHklmValue(RegistryView view, string subKey, string name)
            {
                Dictionary<string, string> values;
                string v;
                string key = (view == RegistryView.Registry64 ? "64" : "32") + "|" + subKey;
                if (!HklmRegistry.TryGetValue(key, out values)) return null;
                return values.TryGetValue(name ?? "", out v) ? v : null;
            }

            internal override bool ExportHkcuKey(string subKey, string regFile, out string error)
            {
                error = null;
                if (FailExport.Contains(subKey)) { error = "simulated export failure"; return false; }
                File.WriteAllText(regFile, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\" + subKey + "]\r\n");
                return true;
            }

            internal override bool DeleteHkcuKeyTree(string subKey, out string error)
            {
                error = null;
                List<string> gone = new List<string>();
                foreach (string k in Hkcu.Keys)
                    if (string.Equals(k, subKey, StringComparison.OrdinalIgnoreCase)
                        || k.StartsWith(subKey + "\\", StringComparison.OrdinalIgnoreCase)) gone.Add(k);
                foreach (string k in gone) Hkcu.Remove(k);
                Deleted.Add(subKey);
                return true;
            }

            internal override List<string> RunningRobloxImagePaths() { return new List<string>(Running); }

            internal override bool IsReparsePoint(string p)
            {
                if (ReparsePath != null && string.Equals(p, ReparsePath, StringComparison.OrdinalIgnoreCase)) return true;
                return base.IsReparsePoint(p);
            }

            internal string StaleDir { get { return Path.Combine(LocalVersionsRoot, "version-f0ea5da9412f4e35"); } }
            internal string StaleExe { get { return Path.Combine(StaleDir, "RobloxPlayerBeta.exe"); } }
            internal string StaleInstaller { get { return Path.Combine(StaleDir, "RobloxPlayerInstaller.exe"); } }
            internal string NewestDir { get { return Path.Combine(Root, "PF", "Roblox", "Versions", "version-4ea8e85481e34f46"); } }
            internal string NewestExe { get { return Path.Combine(NewestDir, "RobloxPlayerBeta.exe"); } }
            internal string LogFile { get { return Path.Combine(Root, "Local", "Roblox", "logs", "keep.log"); } }
            internal string SettingsFile { get { return Path.Combine(Root, "Local", "Roblox", "GlobalBasicSettings_13.xml"); } }

            internal void Key(string key, string name, string value)
            {
                Dictionary<string, string> values;
                if (!Hkcu.TryGetValue(key, out values)) { values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); Hkcu[key] = values; }
                values[name ?? ""] = value;
            }

            /// <summary>Sets a registry value under both HKLM views (64 and 32 bit).</summary>
            internal void Hklm(string subKey, string name, string value)
            {
                foreach (string view in new string[] { "64", "32" })
                {
                    string key = view + "|" + subKey;
                    Dictionary<string, string> values;
                    if (!HklmRegistry.TryGetValue(key, out values)) { values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); HklmRegistry[key] = values; }
                    values[name ?? ""] = value;
                }
            }

            internal void Build()
            {
                Directory.CreateDirectory(StaleDir);
                File.WriteAllText(StaleExe, "fake player");
                File.WriteAllText(StaleInstaller, "fake installer");
                Directory.CreateDirectory(NewestDir);
                File.WriteAllText(NewestExe, "fake player");
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                File.WriteAllText(LogFile, "log");
                File.WriteAllText(SettingsFile, "<settings/>");
                string command = "\"" + StaleExe + "\" %1";
                Key(RobloxRepair.CandidateKeys[0] + "\\shell\\open\\command", "", command);
                Key(RobloxRepair.CandidateKeys[1] + "\\shell\\open\\command", "", command);
                Key(RobloxRepair.CandidateKeys[0], "", "URL: Roblox Protocol");
                Key(RobloxRepair.CandidateKeys[1], "", "URL: Roblox Protocol");
                Key(RobloxRepair.CandidateKeys[2], "clientExe", StaleExe);
                Key(RobloxRepair.CandidateKeys[2], "", StaleInstaller);
                Key(RobloxRepair.CandidateKeys[2] + "\\Capabilities", "", "caps");
                Key("Software\\ROBLOX Corporation\\Environments\\roblox-studio", "clientExe", Path.Combine(StaleDir, "RobloxStudioBeta.exe"));
            }
        }

        private static PlayerCandidate Cand(string exe, string source, Version v)
        {
            PlayerCandidate c = new PlayerCandidate();
            c.ExePath = exe;
            c.Source = source;
            c.Version = v;
            return c;
        }

        private static FakeRepairEnvironment NewEnv(bool build)
        {
            FakeRepairEnvironment env = new FakeRepairEnvironment();
            env.Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "repair fixtures-" + Guid.NewGuid().ToString("N"));
            if (build) env.Build();
            return env;
        }

        private static FakeRepairEnvironment NewEnv()
        {
            return NewEnv(true);
        }

        private static string MakeExe(string folder)
        {
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, "RobloxPlayerBeta.exe");
            File.WriteAllText(exe, "fake player");
            return exe;
        }

        private static string PfRoot(FakeRepairEnvironment env)
        {
            return Path.Combine(env.Root, "PF", "Roblox", "Versions");
        }

        private static List<PlayerCandidate> Standard(FakeRepairEnvironment env)
        {
            return new List<PlayerCandidate> { Cand(env.StaleExe, "HKCU", Stale), Cand(env.NewestExe, "HKLM", Newest) };
        }

        private static void Cleanup(FakeRepairEnvironment env)
        {
            try { Directory.Delete(env.Root, true); } catch (Exception) { }
        }

        private static bool StartsWithRoot(FakeRepairEnvironment env, string p)
        {
            return p != null && p.StartsWith(env.Root, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when every path in the audit (items, kept exe, kept registered folders) is inside the fixture root.</summary>
        private static bool AllInsideRoot(FakeRepairEnvironment env, RobloxCopyAudit a)
        {
            foreach (StaleRobloxCopy c in a.Removable)
                if (c.Folder != null && !StartsWithRoot(env, c.Folder)) return false;
            if (a.KeptExe != null && !StartsWithRoot(env, a.KeptExe)) return false;
            foreach (string f in a.KeptRegisteredFolders)
                if (!StartsWithRoot(env, f)) return false;
            return true;
        }

        private static void CheckInside(Action<string, bool> check, string label, FakeRepairEnvironment env, RobloxCopyAudit a)
        {
            check(label + ": every audit path stays inside the fixture root", AllInsideRoot(env, a));
        }

        private static bool ContainsText(List<string> lines, string text)
        {
            foreach (string s in lines) if (s.Contains(text)) return true;
            return false;
        }

        private static bool ContainsFolder(List<StaleRobloxCopy> items, string folder)
        {
            foreach (StaleRobloxCopy c in items)
                if (c.Folder != null && string.Equals(c.Folder, folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool ListHas(List<string> list, string value)
        {
            foreach (string s in list) if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static void Run(Action<string, bool> check)
        {
            string key0 = RobloxRepair.CandidateKeys[0];
            string key1 = RobloxRepair.CandidateKeys[1];
            string key2 = RobloxRepair.CandidateKeys[2];

            // R1: the per-user stale copy with its three keys.
            FakeRepairEnvironment env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                check("repair: audit finds the per-user copy with its three keys", audit.Removable.Count == 1
                    && audit.Removable[0].Folder == env.StaleDir && audit.Removable[0].HkcuKeys.Count == 3
                    && audit.Removable[0].Location == "per-user" && audit.Removable[0].Reason == "old per-user link target");
                check("repair: warning mentions both versions", audit.Warnings.Count == 1
                    && audit.Warnings[0].Contains("0.746.0.7461267") && audit.Warnings[0].Contains("0.747.0.7471481"));
                CheckInside(check, "R1", env, audit);
            }
            finally { Cleanup(env); }

            // R2: an equal or newer HKCU copy gives no warning and no removal.
            env = NewEnv();
            try
            {
                List<PlayerCandidate> equal = new List<PlayerCandidate> { Cand(env.StaleExe, "HKCU", Newest), Cand(env.NewestExe, "HKLM", Newest) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, equal);
                List<PlayerCandidate> newer = new List<PlayerCandidate> { Cand(env.StaleExe, "HKCU", new Version(0, 748, 0, 1)), Cand(env.NewestExe, "HKLM", new Version(0, 748, 0, 1)) };
                RobloxCopyAudit b = RobloxRepair.Audit(env, newer);
                check("repair: equal or newer HKCU copy produces no warning", a.Warnings.Count == 0 && a.Removable.Count == 0
                    && b.Warnings.Count == 0 && b.Removable.Count == 0);
                CheckInside(check, "R2", env, a);
            }
            finally { Cleanup(env); }

            // R3: an HKCU link to an older Program Files copy is warned about and removable with Location "Program Files".
            env = NewEnv();
            try
            {
                string outsideDir = Path.Combine(PfRoot(env), "version-old");
                string outside = MakeExe(outsideDir);
                env.Hkcu.Clear();
                env.Key(key0 + "\\shell\\open\\command", "", "\"" + outside + "\" %1");
                env.Key(key0, "", "URL: Roblox Protocol");
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(outside, "HKCU", Stale), Cand(env.NewestExe, "HKLM", Newest) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: an HKCU link to an older Program Files copy warns and is removable", a.Warnings.Count == 1
                    && a.Removable.Count == 1 && a.Removable[0].Folder == outsideDir && a.Removable[0].Location == "Program Files"
                    && a.Removable[0].HkcuKeys.Count == 1);
                CheckInside(check, "R3", env, a);

                env.Hkcu.Clear();
                RobloxCopyAudit b = RobloxRepair.Audit(env, new List<PlayerCandidate> { Cand(outside, "HKLM", Stale), Cand(env.NewestExe, "HKLM", Newest) });
                check("repair: an older Program Files copy with no HKCU link is an unused copy, not a warning", b.Warnings.Count == 0
                    && b.Removable.Count == 1 && b.Removable[0].Reason == "unused copy" && b.Removable[0].Location == "Program Files");
            }
            finally { Cleanup(env); }

            // R4: keys pointing elsewhere or missing are excluded from the stale item.
            env = NewEnv();
            try
            {
                env.Key(key1 + "\\shell\\open\\command", "", "\"" + env.NewestExe + "\" %1");
                env.Hkcu.Remove(key0 + "\\shell\\open\\command");
                env.Hkcu.Remove(key0);
                RobloxCopyAudit a = RobloxRepair.Audit(env, Standard(env));
                check("repair: keys pointing elsewhere or missing are excluded", a.Removable.Count == 1
                    && a.Removable[0].HkcuKeys.Count == 1 && a.Removable[0].HkcuKeys[0] == key2 && a.Warnings.Count == 1);
                CheckInside(check, "R4", env, a);

                env.Hkcu.Remove(key2);
                env.Hkcu.Remove(key2 + "\\Capabilities");
                RobloxCopyAudit b = RobloxRepair.Audit(env, Standard(env));
                check("repair: with no qualifying key the folder is an unused copy and nothing is warned", b.Warnings.Count == 0
                    && b.Removable.Count == 1 && b.Removable[0].Reason == "unused copy" && b.Removable[0].HkcuKeys.Count == 0);
            }
            finally { Cleanup(env); }

            // R5, R6, R7: refusals while a running image (beta, installer or unreadable) blocks the plan.
            string[] runningNames = new string[] { "stale beta", "stale installer", "unreadable path" };
            for (int i = 0; i < 3; i++)
            {
                env = NewEnv();
                try
                {
                    RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                    env.Running.Add(i == 0 ? env.StaleExe : (i == 1 ? env.StaleInstaller : null));
                    string report, backup;
                    RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                    check("repair: refused while " + runningNames[i] + " is running", outcome == RepairOutcome.Refused
                        && Directory.Exists(env.StaleDir) && env.Hkcu.Count == 7 && env.Deleted.Count == 0
                        && !Directory.Exists(env.BackupRoot));
                }
                finally { Cleanup(env); }
            }

            // R8: a running newest copy does not block the removal.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                env.Running.Add(env.NewestExe);
                string report, backup;
                check("repair: a running newest copy does not block the removal",
                    RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup) == RepairOutcome.Removed);
            }
            finally { Cleanup(env); }

            // R9: success removes keys and folder, backs up three keys, leaves everything else alone.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                check("repair: success removes the keys and the folder", outcome == RepairOutcome.Removed
                    && !Directory.Exists(env.StaleDir) && env.Deleted.Count == 3
                    && !env.Hkcu.ContainsKey(key2 + "\\Capabilities")
                    && !env.Hkcu.ContainsKey(key0 + "\\shell\\open\\command")
                    && report.Contains("Backup: "));
                check("repair: success backs up three .reg files", backup == Path.Combine(env.BackupRoot, "20261115-150000")
                    && Directory.GetFiles(backup, "*.reg").Length == 3);
                check("repair: success leaves Studio, the newest copy, logs and settings alone",
                    env.Hkcu.ContainsKey("Software\\ROBLOX Corporation\\Environments\\roblox-studio")
                    && File.Exists(env.NewestExe) && File.Exists(env.LogFile) && File.Exists(env.SettingsFile));
            }
            finally { Cleanup(env); }

            // R10: a failed backup deletes nothing.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                env.FailExport.Add(key1);
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                check("repair: a failed backup deletes nothing", outcome == RepairOutcome.Failed && env.Deleted.Count == 0
                    && Directory.Exists(env.StaleDir) && report.Contains("nothing was deleted"));
            }
            finally { Cleanup(env); }

            // R11: tampered plans (outside the roots, foreign keys, the newest copy) are refused.
            env = NewEnv();
            try
            {
                StaleRobloxCopy good = RobloxRepair.Audit(env, Standard(env)).Removable[0];
                StaleRobloxCopy newestItem = new StaleRobloxCopy();
                newestItem.Folder = env.NewestDir;
                newestItem.Location = "Program Files";
                StaleRobloxCopy outsideItem = new StaleRobloxCopy();
                outsideItem.Folder = Path.Combine(env.LocalVersionsRoot, "..", "..", "x");
                outsideItem.Location = "per-user";
                outsideItem.HkcuKeys = new List<string>(good.HkcuKeys);
                StaleRobloxCopy foreignItem = new StaleRobloxCopy();
                foreignItem.Location = "registry";
                foreignItem.HkcuKeys = new List<string> { "Software\\ROBLOX Corporation\\Environments\\roblox-studio" };
                List<StaleRobloxCopy> bad = new List<StaleRobloxCopy> { newestItem, outsideItem, foreignItem };
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, bad, Standard(env), out report, out backup);
                check("repair: plans outside the Versions folders or with foreign keys are refused", outcome == RepairOutcome.Refused
                    && env.Deleted.Count == 0 && Directory.Exists(env.NewestDir) && Directory.Exists(env.StaleDir));
            }
            finally { Cleanup(env); }

            // R12: a locked file gives a partial removal with a failure report.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                string report, backup;
                RepairOutcome outcome;
                using (new FileStream(env.StaleInstaller, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                }
                check("repair: a locked file gives a partial removal with a failure report", outcome == RepairOutcome.PartiallyRemoved
                    && env.Deleted.Count == 3 && report.Contains("failed"));
            }
            finally { Cleanup(env); }

            // R13: no candidates gives an empty audit.
            env = NewEnv();
            try
            {
                RobloxCopyAudit a = RobloxRepair.Audit(env, null);
                RobloxCopyAudit b = RobloxRepair.Audit(env, new List<PlayerCandidate>());
                check("repair: audit with no candidates is empty", a.Warnings.Count == 0 && a.Removable.Count == 0 && a.Notes.Count == 0
                    && b.Warnings.Count == 0 && b.Removable.Count == 0 && b.Notes.Count == 0);
            }
            finally { Cleanup(env); }

            // T1: THIS-PC scenario. HKLM registers the 12ec channel build; Cookie Jar launches a6be.
            env = NewEnv(false);
            try
            {
                string pf = PfRoot(env);
                string pf12 = MakeExe(Path.Combine(pf, "version-12ec623f6ec74054"));
                string pfA6 = MakeExe(Path.Combine(pf, "version-a6be0dc9d0dd480e"));
                string localA6 = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-a6be0dc9d0dd480e"));
                Directory.CreateDirectory(Path.Combine(env.LocalVersionsRoot, "version-5580aaaa"));
                Directory.CreateDirectory(Path.Combine(env.LocalVersionsRoot, "version-673dbbbb"));
                string p744 = MakeExe(Path.Combine(pf, "version-744a"));
                string p745 = MakeExe(Path.Combine(pf, "version-745a"));
                string p746 = MakeExe(Path.Combine(pf, "version-746a"));
                string registeredCommand = "\"" + pf12 + "\" \"%1\"";
                env.Hklm(key0 + "\\shell\\open\\command", "", registeredCommand);
                env.Hklm(key1 + "\\shell\\open\\command", "", registeredCommand);
                env.Hklm(key2, "clientExe", pf12);
                env.Hklm(key2, "version", "version-12ec623f6ec74054");
                Version a6 = new Version(0, 749, 0, 7491426);
                List<PlayerCandidate> cands = new List<PlayerCandidate> {
                    Cand(pf12, "HKLM", new Version(0, 749, 541, 7490015)),
                    Cand(pfA6, "scan", a6), Cand(localA6, "scan", a6),
                    Cand(p744, "scan", new Version(0, 744, 0, 7441111)),
                    Cand(p745, "scan", new Version(0, 745, 0, 7451111)),
                    Cand(p746, "scan", new Version(0, 746, 0, 7461111)) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: this-PC scenario gives no warning", a.Warnings.Count == 0);
                check("repair: this-PC scenario logs the channel note", ContainsText(a.Notes, "channels"));
                check("repair: this-PC scenario removes the five unused copies", a.Removable.Count == 5
                    && ContainsFolder(a.Removable, Path.Combine(env.LocalVersionsRoot, "version-5580aaaa"))
                    && ContainsFolder(a.Removable, Path.Combine(env.LocalVersionsRoot, "version-673dbbbb"))
                    && ContainsFolder(a.Removable, Path.Combine(pf, "version-744a"))
                    && ContainsFolder(a.Removable, Path.Combine(pf, "version-745a"))
                    && ContainsFolder(a.Removable, Path.Combine(pf, "version-746a")));
                check("repair: this-PC scenario never lists the registered or launched copies", !ContainsFolder(a.Removable, Path.GetDirectoryName(pf12))
                    && !ContainsFolder(a.Removable, Path.GetDirectoryName(pfA6)) && !ContainsFolder(a.Removable, Path.GetDirectoryName(localA6)));
                check("repair: this-PC scenario keeps the registered folder", ListHas(a.KeptRegisteredFolders, Path.GetDirectoryName(pf12)));
                CheckInside(check, "T1", env, a);
            }
            finally { Cleanup(env); }

            // T2: an HKLM-registered folder is never removable, even older with a missing exe. HKLM-only differences never warn.
            env = NewEnv(false);
            try
            {
                string pf = PfRoot(env);
                string newestExe = MakeExe(Path.Combine(pf, "version-4ea8e85481e34f46"));
                Directory.CreateDirectory(Path.Combine(pf, "version-1111aaaa"));
                string oldExe = MakeExe(Path.Combine(pf, "version-2222bbbb"));
                env.Hklm(key0 + "\\shell\\open\\command", "", "\"" + Path.Combine(pf, "version-1111aaaa", "RobloxPlayerBeta.exe") + "\" %1");
                env.Hklm(key2, "clientExe", oldExe);
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(newestExe, "scan", Newest), Cand(oldExe, "HKLM", Stale) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: an HKLM-registered folder is never removable and HKLM differences never warn",
                    a.Removable.Count == 0 && a.Warnings.Count == 0);
                CheckInside(check, "T2", env, a);
            }
            finally { Cleanup(env); }

            // T3: several stale copies are removed in one call.
            env = NewEnv();
            try
            {
                string extraA = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-aaaa1111"));
                string extraB = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-bbbb2222"));
                List<PlayerCandidate> cands = Standard(env);
                cands.Add(Cand(extraA, "scan", new Version(0, 745, 0, 7451000)));
                cands.Add(Cand(extraB, "scan", new Version(0, 744, 0, 7441000)));
                RobloxCopyAudit audit = RobloxRepair.Audit(env, cands);
                check("repair: three stale copies are all found", audit.Removable.Count == 3 && audit.Warnings.Count == 1);
                CheckInside(check, "T3", env, audit);
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, new List<PlayerCandidate>(cands), out report, out backup);
                check("repair: several stale copies are removed in one call", outcome == RepairOutcome.Removed
                    && !Directory.Exists(env.StaleDir) && !Directory.Exists(Path.GetDirectoryName(extraA))
                    && !Directory.Exists(Path.GetDirectoryName(extraB)) && env.Deleted.Count == 3
                    && Directory.GetFiles(backup, "*.reg").Length == 3);
            }
            finally { Cleanup(env); }

            // T4: a dangling HKCU link gives one W2 warning and a keys-only item; only that key is removed.
            env = NewEnv(false);
            try
            {
                string pf = PfRoot(env);
                string newestExe = MakeExe(Path.Combine(pf, "version-4ea8e85481e34f46"));
                env.Hklm(key0 + "\\shell\\open\\command", "", "\"" + newestExe + "\" %1");
                env.Hklm(key2, "clientExe", newestExe);
                string deadExe = Path.Combine(env.LocalVersionsRoot, "version-dead0000", "RobloxPlayerBeta.exe");
                env.Key(key0, "", "URL: Roblox Protocol");
                env.Key(key0 + "\\shell\\open\\command", "", "\"" + deadExe + "\" %1");
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(newestExe, "HKLM", Newest) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: a dangling per-user link gives one warning", a.Warnings.Count == 1
                    && a.Warnings[0].Contains("HKEY_CURRENT_USER\\" + key0));
                check("repair: a dangling per-user link becomes a keys-only item", a.Removable.Count == 1
                    && a.Removable[0].Folder == null && a.Removable[0].Location == "registry" && a.Removable[0].HkcuKeys.Count == 1
                    && a.Removable[0].HkcuKeys[0] == key0);
                CheckInside(check, "T4", env, a);
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, a.Removable, new List<PlayerCandidate>(cands), out report, out backup);
                check("repair: a dangling link is backed up and removed without deleting a folder", outcome == RepairOutcome.Removed
                    && env.Deleted.Count == 1 && env.Deleted[0] == key0 && !env.Hkcu.ContainsKey(key0 + "\\shell\\open\\command")
                    && Directory.GetFiles(backup, "*.reg").Length == 1 && Directory.Exists(newestExe.Substring(0, newestExe.LastIndexOf('\\'))));
            }
            finally { Cleanup(env); }

            // T5: a current HKCU link that shadows an older HKLM registration gives no warning and removes nothing.
            env = NewEnv(false);
            try
            {
                string pf = PfRoot(env);
                string newestExe = MakeExe(Path.Combine(pf, "version-4ea8e85481e34f46"));
                string oldExe = MakeExe(Path.Combine(pf, "version-0ld0ld0ld"));
                env.Key(key0, "", "URL: Roblox Protocol");
                env.Key(key0 + "\\shell\\open\\command", "", "\"" + newestExe + "\" %1");
                env.Hklm(key2, "clientExe", oldExe);
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(newestExe, "HKCU", Newest), Cand(oldExe, "HKLM", Stale) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: a current HKCU link shadowing an older HKLM copy is silent", a.Warnings.Count == 0 && a.Removable.Count == 0);
                CheckInside(check, "T5", env, a);
            }
            finally { Cleanup(env); }

            // T6: unknown-version and candidate-less folders are not removable; an exe-less folder is, with PlayerExe null.
            env = NewEnv(false);
            try
            {
                string newestExe = MakeExe(NewestDirFor(env));
                string unknownExe = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-unk00000"));
                string noCandExe = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-nocand00"));
                Directory.CreateDirectory(Path.Combine(env.LocalVersionsRoot, "version-empty000"));
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(newestExe, "HKLM", Newest), Cand(unknownExe, "scan", null) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                check("repair: unknown-version and candidate-less folders are not removable", a.Warnings.Count == 0
                    && a.Removable.Count == 1 && a.Removable[0].Folder == Path.Combine(env.LocalVersionsRoot, "version-empty000")
                    && a.Removable[0].PlayerExe == null);
                CheckInside(check, "T6", env, a);

                // A player-less folder with content (Roblox Studio) must never be offered for removal.
                string studioDir = Path.Combine(env.LocalVersionsRoot, "version-studio000");
                Directory.CreateDirectory(studioDir);
                File.WriteAllText(Path.Combine(studioDir, "RobloxStudioBeta.exe"), "studio");
                RobloxCopyAudit b = RobloxRepair.Audit(env, cands);
                bool studioListed = false;
                foreach (StaleRobloxCopy s in b.Removable) if (s.Folder == studioDir) studioListed = true;
                check("repair: a non-empty folder without a player exe (Studio) is never removable", !studioListed);
            }
            finally { Cleanup(env); }

            // T7: an installer running from any path, or an unreadable running path, refuses everything.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                env.Running.Add(@"D:\games\RobloxPlayerInstaller.exe");
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                check("repair: a running installer from any path refuses with the never-end message", outcome == RepairOutcome.Refused
                    && report.Contains("Cookie Jar never ends the installer") && env.Deleted.Count == 0 && Directory.Exists(env.StaleDir));
                env.Running.Clear();
                env.Running.Add(null);
                outcome = RobloxRepair.Execute(env, audit.Removable, Standard(env), out report, out backup);
                check("repair: an unreadable running path refuses", outcome == RepairOutcome.Refused && env.Deleted.Count == 0);
            }
            finally { Cleanup(env); }

            // T8: a re-audit inside Execute refuses items that no longer qualify.
            env = NewEnv();
            try
            {
                RobloxCopyAudit audit = RobloxRepair.Audit(env, Standard(env));
                List<PlayerCandidate> fresh = new List<PlayerCandidate> { Cand(env.StaleExe, "HKCU", new Version(0, 748, 0, 1)), Cand(env.NewestExe, "HKLM", Newest) };
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, fresh, out report, out backup);
                check("repair: a re-audit refuses a folder that became the newest copy", outcome == RepairOutcome.Refused
                    && report.Contains("no longer qualifies") && Directory.Exists(env.StaleDir) && env.Deleted.Count == 0);
            }
            finally { Cleanup(env); }
            env = NewEnv();
            try
            {
                string extra = MakeExe(Path.Combine(env.LocalVersionsRoot, "version-extra000"));
                List<PlayerCandidate> cands = Standard(env);
                cands.Add(Cand(extra, "scan", new Version(0, 745, 0, 7451000)));
                RobloxCopyAudit audit = RobloxRepair.Audit(env, cands);
                List<PlayerCandidate> fresh = new List<PlayerCandidate> { Cand(env.StaleExe, "HKCU", new Version(0, 748, 0, 1)), Cand(env.NewestExe, "HKLM", Newest), Cand(extra, "scan", new Version(0, 745, 0, 7451000)) };
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, audit.Removable, fresh, out report, out backup);
                check("repair: a mixed plan gives a partial removal", outcome == RepairOutcome.PartiallyRemoved
                    && !Directory.Exists(Path.GetDirectoryName(extra)) && Directory.Exists(env.StaleDir));
            }
            finally { Cleanup(env); }

            // T9: a reparse-point folder is excluded from the audit and refused by Execute; a PF copy with no keys has no backup.
            env = NewEnv();
            try
            {
                env.ReparsePath = env.StaleDir;
                RobloxCopyAudit a = RobloxRepair.Audit(env, Standard(env));
                check("repair: a reparse-point folder is excluded from the audit", a.Removable.Count == 0);
                CheckInside(check, "T9a", env, a);
                StaleRobloxCopy forced = new StaleRobloxCopy();
                forced.Folder = env.StaleDir;
                forced.Location = "per-user";
                forced.HkcuKeys = new List<string>(new string[] { key2 });
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, new List<StaleRobloxCopy> { forced }, Standard(env), out report, out backup);
                check("repair: a reparse-point folder is refused by Execute", outcome == RepairOutcome.Refused && Directory.Exists(env.StaleDir));
                env.ReparsePath = null;
            }
            finally { Cleanup(env); }
            env = NewEnv();
            try
            {
                string oldDir = Path.Combine(PfRoot(env), "version-old000");
                string oldExe = MakeExe(oldDir);
                List<PlayerCandidate> cands = new List<PlayerCandidate> { Cand(env.NewestExe, "HKLM", Newest), Cand(oldExe, "scan", Stale) };
                RobloxCopyAudit a = RobloxRepair.Audit(env, cands);
                string report, backup;
                RepairOutcome outcome = RobloxRepair.Execute(env, a.Removable, new List<PlayerCandidate>(cands), out report, out backup);
                check("repair: a Program Files copy with no keys is removed without a backup", outcome == RepairOutcome.Removed
                    && !Directory.Exists(oldDir) && backup == null && report.Contains("No registry keys were changed."));
            }
            finally { Cleanup(env); }

            // T10: the fixture-only environment never reports its paths outside the fixture root (checked above in each audit).
        }

        private static string NewestDirFor(FakeRepairEnvironment env)
        {
            return Path.Combine(PfRoot(env), "version-4ea8e85481e34f46");
        }
    }
}
