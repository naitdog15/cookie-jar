using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RbxMulti
{
    // Local, per-PC Roblox change reports. Written only into the gitignored diagnostics\ folder of a
    // local Cookie Jar checkout. Never runs git, never uploads, never opens the network. Every public or
    // internal method here is non-throwing unless stated otherwise.

    internal sealed class InstallerLogFacts
    {
        public string FileName;        // Path.GetFileName only, never a full path
        public DateTime LastWriteUtc;
        public string VersionName;     // "version-xxxx" or null
        public string Channel;         // null when absent
    }

    internal sealed class RobloxChangeInputs
    {
        public RobloxHealthKind Kind;
        public string NoticeLevel;            // "Info"/"Warning"
        public string NoticeText;             // RobloxHealthNotice.Text (untrusted; scrubbed when rendered)
        public string BuildKey;               // notice.BuildKey, never null ("unknown")
        public string PreviousBuildKey;       // may be null
        public LaunchOutcome Outcome;
        public bool SingletonClosed;
        public int ClosedCount;
        public int OtherClientsRunning;
        public bool InstallerHandOff;
        public bool LostExistingClient;       // obs.LostExistingPid != 0 (no PID stored)
        public List<string> NamedObjectsSeen = new List<string>();
        public string PlayerExeFolderName;    // e.g. "version-abc123"; folder NAME only, may be null
        public InstallerLogFacts Installer;   // may be null
        public string LauncherLogText;        // raw recent launcher.log text, may be null
        public List<string> SensitiveNames = new List<string>(); // usernames, labels, user ids, Windows user/machine names
        public string AppVersion;             // AppVersion.Display
        public DateTime NowLocal;
    }

    internal sealed class ChangeCandidate
    {
        public string Id;        // stable id, e.g. "renamed-objects"
        public int Score;        // 0..100
        public string Title;
        public string Why;       // one evidence sentence built from the inputs
        public List<string> Inspect = new List<string>(); // e.g. "src/HandleCloser.cs: IsSingletonHandle, SingletonEventName, SingletonMutexName"
    }

    internal sealed class RobloxChangeWriteResult
    {
        public bool Written;
        public string RelativePath;   // "diagnostics\\<file>.md" when Written, else null
        public string SkipReason;     // "no-repo" | "duplicate" | "gitignore" | null
        public string Error;          // "<ExceptionType>: <scrubbed message>" when something failed, else null
    }

    internal static class RobloxChangeReport
    {
        internal const string DiagnosticsFolderName = "diagnostics";
        internal const string RepoSlug = "naitdog15/cookie-jar";
        internal const string ExpectedMutexName = "ROBLOX_singletonMutex";
        internal const string ExpectedEventName = "ROBLOX_singletonEvent";
        internal const string StoredRepoFileName = "diagnostics-repo.path";
        internal const string DedupeFileName = "diagnostics-reports.settings";
        internal const int MaxLauncherLines = 60;
        internal const int InstallerTailBytes = 256 * 1024;
        internal const int MaxDedupeEntries = 200;

        private const int MaxCandidates = 6;
        private const int MaxNamesShown = 40;
        private const int MaxLineLength = 400;
        private const int MaxSlugLength = 60;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly object Gate = new object();

        private static readonly Regex GitHubRemoteLine = new Regex(
            @"(?im)^\s*url\s*=\s*\S*github\.com[/:]naitdog15/cookie-jar(\.git)?/?\s*$",
            RegexOptions.CultureInvariant);
        private static readonly Regex SidPattern = new Regex(@"S-1-5-21-\d+(-\d+){2,4}", RegexOptions.CultureInvariant);
        private static readonly Regex EmailPattern = new Regex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+", RegexOptions.CultureInvariant);
        private static readonly Regex TrackerIdPattern = new Regex(@"(?i)(browsertrackerid[=:])\d+", RegexOptions.CultureInvariant);
        private static readonly Regex OpaquePattern = new Regex(@"[A-Za-z0-9+/=_%-]{40,}", RegexOptions.CultureInvariant);

        // ---------- Discovery ----------

        internal static bool IsCookieJarRepo(string folder)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
                string git = Path.Combine(folder, ".git");
                if (!Directory.Exists(git) && !File.Exists(git)) return false;
                if (!File.Exists(Path.Combine(folder, "build.ps1"))) return false;
                if (!File.Exists(Path.Combine(folder, "VERSION"))) return false;
                if (!File.Exists(Path.Combine(folder, Path.Combine("src", "RobloxHealth.cs")))) return false;
                string config = ResolveGitConfig(folder, git);
                if (config == null) return false;
                return GitHubRemoteLine.IsMatch(File.ReadAllText(config));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ResolveGitConfig(string folder, string git)
        {
            try
            {
                if (Directory.Exists(git))
                {
                    string own = Path.Combine(git, "config");
                    return File.Exists(own) ? own : null;
                }

                string gitDir = null;
                foreach (string raw in File.ReadAllLines(git))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    {
                        gitDir = line.Substring(7).Trim();
                        break;
                    }
                }
                if (string.IsNullOrEmpty(gitDir)) return null;

                string meta = Path.Combine(folder, gitDir);
                string direct = Path.Combine(meta, "config");
                if (File.Exists(direct)) return direct;

                string commonFile = Path.Combine(meta, "commondir");
                if (File.Exists(commonFile))
                {
                    string rel = File.ReadAllText(commonFile).Trim();
                    if (rel.Length == 0) return null;
                    string common = Path.Combine(meta, rel);
                    string shared = Path.Combine(common, "config");
                    return File.Exists(shared) ? shared : null;
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static string FindRepo(string startDir, string storedPathFile)
        {
            try
            {
                if (!string.IsNullOrEmpty(startDir))
                {
                    string d = Path.GetFullPath(startDir);
                    while (!string.IsNullOrEmpty(d))
                    {
                        string[] candidates = new string[] { d, Path.Combine(d, "cookie-jar"), Path.Combine(d, "CookieJar") };
                        foreach (string candidate in candidates)
                        {
                            if (IsCookieJarRepo(candidate))
                            {
                                string full = Path.GetFullPath(candidate);
                                WriteStoredPath(storedPathFile, full);
                                return full;
                            }
                        }
                        string parent = Path.GetDirectoryName(d);
                        if (string.IsNullOrEmpty(parent) || string.Equals(parent, d, StringComparison.OrdinalIgnoreCase)) break;
                        d = parent;
                    }
                }

                if (!string.IsNullOrEmpty(storedPathFile) && File.Exists(storedPathFile))
                {
                    string stored = ReadFirstTrimmedLine(storedPathFile);
                    if (!string.IsNullOrEmpty(stored) && IsCookieJarRepo(stored)) return stored;
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WriteStoredPath(string storedPathFile, string repo)
        {
            if (string.IsNullOrEmpty(storedPathFile)) return;
            try
            {
                string dir = Path.GetDirectoryName(storedPathFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(storedPathFile, repo + "\r\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // A stored path is only a convenience; a failed write is ignored.
            }
        }

        private static string ReadFirstTrimmedLine(string path)
        {
            try
            {
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length > 0) return line;
                }
            }
            catch (Exception)
            {
                // Unreadable stored path means no fallback.
            }
            return null;
        }

        // ---------- Inputs ----------

        internal static InstallerLogFacts ReadNewestInstallerLog(string logsFolder, DateTime notBeforeUtc)
        {
            try
            {
                if (string.IsNullOrEmpty(logsFolder) || !Directory.Exists(logsFolder)) return null;

                FileInfo best = null;
                foreach (string path in Directory.GetFiles(logsFolder, "*.log", SearchOption.TopDirectoryOnly))
                {
                    FileInfo info = new FileInfo(path);
                    if (info.Name.IndexOf("Installer", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (info.LastWriteTimeUtc < notBeforeUtc) continue;
                    if (best == null || info.LastWriteTimeUtc > best.LastWriteTimeUtc) best = info;
                }
                if (best == null) return null;

                string text;
                using (FileStream stream = new FileStream(best.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0L, stream.Length - InstallerTailBytes);
                    stream.Seek(start, SeekOrigin.Begin);
                    int wanted = (int)(stream.Length - start);
                    byte[] buffer = new byte[wanted];
                    int read = 0;
                    while (read < wanted)
                    {
                        int n = stream.Read(buffer, read, wanted - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    text = Encoding.UTF8.GetString(buffer, 0, read);
                }

                InstallerLogFacts facts = ParseInstallerLogText(text) ?? new InstallerLogFacts();
                facts.FileName = Path.GetFileName(best.FullName);
                facts.LastWriteUtc = best.LastWriteTimeUtc;
                return facts;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static InstallerLogFacts ParseInstallerLogText(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                InstallerLogFacts facts = new InstallerLogFacts();
                using (StringReader reader = new StringReader(text))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.IndexOf("-relaunch", StringComparison.OrdinalIgnoreCase) < 0
                            && line.IndexOf("-channel", StringComparison.OrdinalIgnoreCase) < 0) continue;

                        string v;
                        string c;
                        InstanceManager.ParseInstallerTarget(line, out v, out c);
                        if (v != null) facts.VersionName = v;
                        if (c != null) facts.Channel = c;
                    }
                }
                return facts;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static List<string> SelectLauncherLines(string launcherLogText, IList<string> sensitiveNames, int maxLines)
        {
            List<string> result = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(launcherLogText) || maxLines <= 0) return result;

                string[] keywords = new string[] { "Roblox", "singleton", "installer", "update", "handle", "multi-instance", "player", "launch", "Start-up", "PID" };
                List<string> matches = new List<string>();
                using (StringReader reader = new StringReader(launcherLogText))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string t = line.TrimStart();
                        if (t.StartsWith("--- ", StringComparison.Ordinal) || t.StartsWith("(Older content", StringComparison.Ordinal)) continue;
                        bool keep = false;
                        foreach (string keyword in keywords)
                        {
                            if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) { keep = true; break; }
                        }
                        if (keep) matches.Add(line);
                    }
                }

                int start = Math.Max(0, matches.Count - maxLines);
                for (int i = start; i < matches.Count; i++)
                {
                    string scrubbed = Scrub(matches[i], sensitiveNames).TrimEnd();
                    if (scrubbed.Trim().Length == 0) continue;
                    if (scrubbed.Length > MaxLineLength) scrubbed = scrubbed.Substring(0, MaxLineLength);
                    result.Add(scrubbed.Replace("```", "'''"));
                }
            }
            catch (Exception)
            {
                // Return whatever was gathered.
            }
            return result;
        }

        // ---------- Scrub ----------

        internal static string Scrub(string text, IList<string> sensitiveNames)
        {
            if (text == null) return "";
            try
            {
                string s = DiagnosticReport.Redact(text);
                if (!text.EndsWith("\n", StringComparison.Ordinal) && s.EndsWith(Environment.NewLine, StringComparison.Ordinal))
                    s = s.Substring(0, s.Length - Environment.NewLine.Length);

                if (sensitiveNames != null)
                {
                    List<string> names = new List<string>();
                    foreach (string raw in sensitiveNames)
                    {
                        if (raw == null) continue;
                        string n = raw.Trim();
                        if (n.Length < 3) continue;
                        bool dup = false;
                        foreach (string existing in names)
                        {
                            if (string.Equals(existing, n, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                        }
                        if (!dup) names.Add(n);
                    }
                    names.Sort(delegate(string a, string b)
                    {
                        int cmp = b.Length.CompareTo(a.Length);
                        return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
                    });
                    foreach (string n in names)
                    {
                        string label = IsAllDigits(n) ? "[account-id]" : "[account]";
                        Regex pattern = new Regex(@"(?<![A-Za-z0-9_])" + Regex.Escape(n) + @"(?![A-Za-z0-9_])",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        s = pattern.Replace(s, label);
                    }
                }

                s = SidPattern.Replace(s, "[sid]");
                s = EmailPattern.Replace(s, "[email]");
                s = TrackerIdPattern.Replace(s, "$1[id]");
                s = OpaquePattern.Replace(s, "[redacted]");
                return s;
            }
            catch (Exception)
            {
                return "[scrub-failed]";
            }
        }

        private static bool IsAllDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        // ---------- Ranking ----------

        private sealed class ChangeFacts
        {
            public bool HasExpected;
            public int Lookalikes;
            public bool NamesEmpty;
            public bool DefaultChannel;
            public bool BuildMismatch;
        }

        private sealed class CandidateDef
        {
            public string Id;
            public string Title;
            public string[] Inspect;
        }

        private sealed class ScoredCandidate
        {
            public ChangeCandidate Candidate;
            public int Order;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static ChangeFacts ComputeFacts(RobloxChangeInputs x)
        {
            ChangeFacts f = new ChangeFacts();
            List<string> names = x.NamedObjectsSeen ?? new List<string>();
            f.NamesEmpty = names.Count == 0;
            foreach (string raw in names)
            {
                if (raw == null) continue;
                string leaf = raw.Substring(raw.LastIndexOf('\\') + 1);
                if (Same(leaf, ExpectedMutexName) || Same(leaf, ExpectedEventName))
                {
                    f.HasExpected = true;
                    continue;
                }
                if (leaf.IndexOf("singleton", StringComparison.OrdinalIgnoreCase) >= 0
                    || leaf.StartsWith("ROBLOX", StringComparison.OrdinalIgnoreCase))
                    f.Lookalikes++;
            }

            f.DefaultChannel = x.Installer == null
                || string.IsNullOrEmpty(x.Installer.Channel)
                || Same(x.Installer.Channel, "production")
                || Same(x.Installer.Channel, "live");

            f.BuildMismatch = x.Installer != null
                && x.Installer.VersionName != null
                && x.PlayerExeFolderName != null
                && !Same(x.Installer.VersionName, x.PlayerExeFolderName);
            return f;
        }

        private static List<CandidateDef> Catalog()
        {
            List<CandidateDef> list = new List<CandidateDef>();
            list.Add(Def("renamed-objects", "Roblox renamed or added its single-instance objects",
                "src/HandleCloser.cs: SingletonEventName, SingletonMutexName, IsSingletonHandle",
                "src/MultiInstanceGuard.cs: EnsureReady"));
            list.Add(Def("close-failed", "The expected objects exist but Cookie Jar did not close them in time",
                "src/HandleCloser.cs: CloseSingletons, IsSingletonHandle, QueryNameWithTimeout",
                "src/InstanceManager.cs: LaunchAccountOnce (CloseSingletons loop), WatchLoop"));
            list.Add(Def("names-unreadable", "Cookie Jar could not read the new client's object names",
                "src/HandleCloser.cs: ListNamedSyncObjects, IsNameQueryableType, IsElevated",
                "app.manifest: requireAdministrator"));
            list.Add(Def("new-mechanism", "Roblox now enforces one instance another way (not a named mutex/event)",
                "src/InstanceManager.cs: LaunchAccountOnce (lostPid / newInstaller branch)",
                "src/TicketLauncher.cs: BuildPlayerStartInfo",
                "src/HandleCloser.cs: IsNameQueryableType"));
            list.Add(Def("channel-build", "The launch asks for a different Roblox build or channel than the installed player",
                "src/TicketLauncher.cs: BuildLaunchUri (sends an empty '+channel:+')",
                "src/RobloxLocator.cs: CompareRobloxVersions, ResolveCore",
                "src/InstanceManager.cs: ParseInstallerTarget"));
            list.Add(Def("handoff-retry", "The installer hand-off wait/retry did not move to the new build",
                "src/InstanceManager.cs: LaunchAccount, WaitForUpdateToFinish",
                "src/RobloxLocator.cs: FindPlayerExeForVersion"));
            list.Add(Def("locator", "The Roblox player moved or Cookie Jar picked a stale copy",
                "src/RobloxLocator.cs: GetVersionsRoots, AddVersionsRoot, ResolveCore, ListPlayers, FindPlayerExe"));
            list.Add(Def("mid-update", "Roblox was part-way through installing an update",
                "src/InstanceManager.cs: WaitForUpdateToFinish",
                "src/RobloxLocator.cs: FindPlayerExe"));
            list.Add(Def("play-ui", "Roblox UI changed so Play-button or window detection no longer matches",
                "src/PlayButtonDetector.cs: Find, Evaluate",
                "src/InstanceManager.cs: LaunchAccountOnce (stable window wait)"));
            return list;
        }

        private static CandidateDef Def(string id, string title, params string[] inspect)
        {
            CandidateDef d = new CandidateDef();
            d.Id = id;
            d.Title = title;
            d.Inspect = inspect;
            return d;
        }

        private static int ScoreFor(string id, RobloxChangeInputs x, ChangeFacts f)
        {
            RobloxHealthKind k = x.Kind;
            bool renamedKind = k == RobloxHealthKind.MechanismChanged || k == RobloxHealthKind.ExistingClientClosed;
            switch (id)
            {
                case "renamed-objects":
                    if (renamedKind)
                    {
                        if (f.Lookalikes > 0 && !f.HasExpected) return 90;
                        if (!f.NamesEmpty && !f.HasExpected) return 70;
                        return 35;
                    }
                    if (k == RobloxHealthKind.UpdateHandOff || k == RobloxHealthKind.RobloxUpdated) return 20;
                    return 0;
                case "close-failed":
                    if (k == RobloxHealthKind.MechanismChanged) return f.HasExpected ? 95 : 25;
                    if (k == RobloxHealthKind.ExistingClientClosed) return f.HasExpected ? 65 : 25;
                    return 0;
                case "names-unreadable":
                    return f.NamesEmpty && renamedKind ? 85 : 0;
                case "new-mechanism":
                    if (k == RobloxHealthKind.ExistingClientClosed) return f.HasExpected ? 80 : 55;
                    if (k == RobloxHealthKind.MechanismChanged) return 45;
                    return 0;
                case "channel-build":
                    if (k == RobloxHealthKind.UpdateHandOff) return !f.DefaultChannel ? 90 : (f.BuildMismatch ? 80 : 70);
                    if (k == RobloxHealthKind.RobloxUpdated) return 30;
                    if (renamedKind) return 15;
                    return 0;
                case "handoff-retry":
                    if (k == RobloxHealthKind.UpdateHandOff) return x.LostExistingClient ? 85 : 75;
                    return 0;
                case "locator":
                    if (k == RobloxHealthKind.PlayerMissing) return 95;
                    if (k == RobloxHealthKind.UpdateHandOff) return 50;
                    if (k == RobloxHealthKind.RobloxUpdated) return 40;
                    return 10;
                case "mid-update":
                    return k == RobloxHealthKind.PlayerMissing ? 60 : 0;
                case "play-ui":
                    if (k == RobloxHealthKind.PlayerMissing) return 0;
                    int s = k == RobloxHealthKind.RobloxUpdated ? 35 : 10;
                    if (x.Outcome == LaunchOutcome.TimedOut) s += 40;
                    return Math.Min(100, s);
                default:
                    return 0;
            }
        }

        private static string WhyFor(string id, RobloxChangeInputs x, ChangeFacts f)
        {
            switch (id)
            {
                case "renamed-objects":
                    if (f.NamesEmpty) return "No object names could be read from the new client.";
                    return "Seen " + f.Lookalikes.ToString(Inv) + " look-alike name" + (f.Lookalikes == 1 ? "" : "s")
                        + " and " + (f.HasExpected ? "an expected name." : "neither expected name.");
                case "close-failed":
                    if (f.HasExpected)
                        return "Expected names were seen; Cookie Jar closed " + x.ClosedCount.ToString(Inv)
                            + " handle(s) and the outcome was " + x.Outcome + ".";
                    return "Neither expected name was seen before the close step.";
                case "names-unreadable":
                    return "No object names could be read from the new client.";
                case "new-mechanism":
                    return f.HasExpected
                        ? "Expected names were seen but the existing client was still closed."
                        : "Neither expected name was seen in the new client.";
                case "channel-build":
                    if (!f.DefaultChannel) return "Installer channel '" + x.Installer.Channel + "' differs from the default.";
                    if (f.BuildMismatch)
                        return "Installer target " + x.Installer.VersionName + " does not match player folder " + x.PlayerExeFolderName + ".";
                    return "Installer target " + (x.Installer == null || x.Installer.VersionName == null ? "not found" : x.Installer.VersionName)
                        + "; player folder " + (x.PlayerExeFolderName ?? "unknown") + ".";
                case "handoff-retry":
                    return x.LostExistingClient
                        ? "An existing client was lost during the installer hand-off."
                        : "The installer hand-off wait ended with no existing client lost.";
                case "locator":
                    return "Health kind " + x.Kind + "; player folder " + (x.PlayerExeFolderName ?? "unknown") + ".";
                case "mid-update":
                    return "A player was missing while an installer hand-off was " + (x.InstallerHandOff ? "seen." : "not seen.");
                case "play-ui":
                    return "Launch outcome " + x.Outcome + " for build " + (x.BuildKey ?? "unknown") + ".";
                default:
                    return "";
            }
        }

        internal static List<ChangeCandidate> RankCandidates(RobloxChangeInputs inputs)
        {
            List<ChangeCandidate> result = new List<ChangeCandidate>();
            try
            {
                if (inputs == null) return result;
                ChangeFacts facts = ComputeFacts(inputs);
                List<CandidateDef> defs = Catalog();
                List<ScoredCandidate> scored = new List<ScoredCandidate>();
                for (int i = 0; i < defs.Count; i++)
                {
                    CandidateDef def = defs[i];
                    int score = ScoreFor(def.Id, inputs, facts);
                    if (score <= 0) continue;

                    ChangeCandidate c = new ChangeCandidate();
                    c.Id = def.Id;
                    c.Score = Math.Min(100, score);
                    c.Title = def.Title;
                    c.Why = Scrub(WhyFor(def.Id, inputs, facts), inputs.SensitiveNames);
                    foreach (string line in def.Inspect) c.Inspect.Add(line);

                    ScoredCandidate sc = new ScoredCandidate();
                    sc.Candidate = c;
                    sc.Order = i;
                    scored.Add(sc);
                }

                scored.Sort(delegate(ScoredCandidate a, ScoredCandidate b)
                {
                    int cmp = b.Candidate.Score.CompareTo(a.Candidate.Score);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });

                for (int i = 0; i < scored.Count && i < MaxCandidates; i++) result.Add(scored[i].Candidate);
            }
            catch (Exception)
            {
                // Partial or empty ranking is safer than a failed report.
            }
            return result;
        }

        // ---------- Rendering ----------

        private static void Line(StringBuilder sb, string text)
        {
            sb.Append(text);
            sb.Append("\r\n");
        }

        private static string YesNo(bool value)
        {
            return value ? "yes" : "no";
        }

        internal static string Render(RobloxChangeInputs inputs, List<ChangeCandidate> ranked)
        {
            if (inputs == null) return "";
            try
            {
                IList<string> names = inputs.SensitiveNames;
                string kind = inputs.Kind.ToString();
                StringBuilder sb = new StringBuilder();

                Line(sb, "# Roblox change report - " + kind + " - " + Scrub(inputs.BuildKey ?? "unknown", names));
                Line(sb, "> Local diagnostics written by Cookie Jar on this PC only. Not committed, uploaded or shared. diagnostics/ is gitignored.");
                Line(sb, "");
                Line(sb, "- Generated - " + inputs.NowLocal.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                Line(sb, "- Cookie Jar version - " + (string.IsNullOrEmpty(inputs.AppVersion) ? "unknown" : Scrub(inputs.AppVersion, names)));
                Line(sb, "- Detector - RobloxHealthMonitor " + kind + " (" + (inputs.NoticeLevel ?? "unknown") + ")");
                Line(sb, "- Roblox build now - " + Scrub(inputs.BuildKey ?? "unknown", names) + "; previous known-good - "
                    + (string.IsNullOrEmpty(inputs.PreviousBuildKey) ? "none recorded" : Scrub(inputs.PreviousBuildKey, names)));
                Line(sb, "- Player folder - " + (string.IsNullOrEmpty(inputs.PlayerExeFolderName) ? "unknown" : Scrub(inputs.PlayerExeFolderName, names)));
                if (inputs.Installer == null)
                {
                    Line(sb, "- Installer target - no recent installer log");
                }
                else
                {
                    Line(sb, "- Installer target - " + (inputs.Installer.VersionName == null ? "not found" : Scrub(inputs.Installer.VersionName, names))
                        + ", channel " + (string.IsNullOrEmpty(inputs.Installer.Channel) ? "not named" : Scrub(inputs.Installer.Channel, names))
                        + " (from " + Scrub(inputs.Installer.FileName ?? "unknown", names) + ")");
                }
                Line(sb, "- Launch - outcome " + inputs.Outcome + ", singleton closed " + YesNo(inputs.SingletonClosed)
                    + " (" + inputs.ClosedCount.ToString(Inv) + "), other clients " + inputs.OtherClientsRunning.ToString(Inv)
                    + ", installer hand-off " + YesNo(inputs.InstallerHandOff) + ", existing client lost " + YesNo(inputs.LostExistingClient));
                Line(sb, "");

                Line(sb, "## Notice");
                Line(sb, Scrub(inputs.NoticeText, names));
                Line(sb, "");

                Line(sb, "## Single-instance objects");
                Line(sb, "Cookie Jar closes `" + ExpectedMutexName + "` and `" + ExpectedEventName + "` (src/HandleCloser.cs).");
                Line(sb, "");
                List<string> seen = inputs.NamedObjectsSeen ?? new List<string>();
                if (seen.Count == 0)
                {
                    Line(sb, "- none could be read");
                }
                else
                {
                    for (int i = 0; i < seen.Count && i < MaxNamesShown; i++)
                    {
                        string raw = seen[i] ?? "";
                        string leaf = raw.Substring(raw.LastIndexOf('\\') + 1);
                        string suffix = "";
                        if (Same(leaf, ExpectedMutexName) || Same(leaf, ExpectedEventName)) suffix = " (expected)";
                        else if (leaf.IndexOf("singleton", StringComparison.OrdinalIgnoreCase) >= 0
                            || leaf.StartsWith("ROBLOX", StringComparison.OrdinalIgnoreCase)) suffix = " (look-alike)";
                        Line(sb, "- " + Scrub(raw, names) + suffix);
                    }
                }
                Line(sb, "");

                Line(sb, "## Candidate causes (most likely first)");
                if (ranked == null || ranked.Count == 0)
                {
                    Line(sb, "- No candidate matched the recorded facts.");
                }
                else
                {
                    for (int i = 0; i < ranked.Count; i++)
                    {
                        ChangeCandidate c = ranked[i];
                        Line(sb, "   " + (i + 1).ToString(Inv) + ". **" + c.Title + "** (score " + c.Score.ToString(Inv) + "). " + c.Why);
                        foreach (string inspect in c.Inspect)
                            Line(sb, "      - Inspect `" + inspect + "`");
                    }
                }
                Line(sb, "");

                Line(sb, "## Recent launcher.log lines (scrubbed)");
                Line(sb, "```text");
                List<string> logLines = SelectLauncherLines(inputs.LauncherLogText, names, MaxLauncherLines);
                if (logLines.Count == 0) Line(sb, "(none)");
                foreach (string logLine in logLines) Line(sb, logLine);
                Line(sb, "```");

                return Scrub(sb.ToString(), names);
            }
            catch (Exception)
            {
                return "# Roblox change report\r\n\r\nRender failed; no details were written.\r\n";
            }
        }

        internal static string ReportFileName(RobloxChangeInputs inputs)
        {
            string stamp = inputs.NowLocal.ToString("yyyyMMdd-HHmmss", Inv);
            return "roblox-" + stamp + "-" + inputs.Kind.ToString() + "-" + Slug(inputs.BuildKey) + ".md";
        }

        private static string Slug(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            StringBuilder sb = new StringBuilder();
            bool lastDash = false;
            foreach (char c in value)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.';
                if (ok)
                {
                    sb.Append(c);
                    lastDash = false;
                }
                else if (!lastDash)
                {
                    sb.Append('-');
                    lastDash = true;
                }
            }
            string s = sb.ToString().Trim('-');
            if (s.Length > MaxSlugLength) s = s.Substring(0, MaxSlugLength).TrimEnd('-');
            return s.Length == 0 ? "unknown" : s;
        }

        internal static string DedupeKey(RobloxHealthKind kind, string buildKey, DateTime nowLocal)
        {
            bool unknown = string.IsNullOrEmpty(buildKey) || string.Equals(buildKey, "unknown", StringComparison.Ordinal);
            string part = unknown
                ? "unknown." + nowLocal.ToString("yyyyMMdd", Inv)
                : Slug(buildKey);
            return "r." + kind.ToString() + "." + part;
        }

        // ---------- Git ignore ----------

        internal static bool EnsureGitIgnored(string repoRoot)
        {
            try
            {
                string path = Path.Combine(repoRoot, ".gitignore");
                string existing = File.Exists(path) ? File.ReadAllText(path) : "";
                foreach (string raw in existing.Split('\n'))
                {
                    string line = raw.Trim();
                    if (string.Equals(line, "diagnostics/", StringComparison.Ordinal)
                        || string.Equals(line, "diagnostics", StringComparison.Ordinal)
                        || string.Equals(line, "/diagnostics/", StringComparison.Ordinal)
                        || string.Equals(line, "/diagnostics", StringComparison.Ordinal))
                        return true;
                }

                StringBuilder add = new StringBuilder();
                if (existing.Length > 0 && !existing.EndsWith("\n", StringComparison.Ordinal)) add.Append("\r\n");
                add.Append("diagnostics/\r\n");
                File.AppendAllText(path, add.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---------- Orchestration ----------

        internal static RobloxChangeWriteResult TryWrite(RobloxChangeInputs inputs, string startDir, string storedPathFile, IRobloxHealthStore dedupe)
        {
            RobloxChangeWriteResult result = new RobloxChangeWriteResult();
            try
            {
                if (inputs == null || dedupe == null)
                {
                    result.Error = "ArgumentNullException";
                    return result;
                }

                lock (Gate)
                {
                    string repo = FindRepo(startDir, storedPathFile);
                    if (repo == null)
                    {
                        result.SkipReason = "no-repo";
                        return result;
                    }

                    string key = DedupeKey(inputs.Kind, inputs.BuildKey, inputs.NowLocal);
                    Dictionary<string, string> values = dedupe.Load() ?? new Dictionary<string, string>(StringComparer.Ordinal);
                    if (values.ContainsKey(key))
                    {
                        result.SkipReason = "duplicate";
                        return result;
                    }

                    if (!EnsureGitIgnored(repo))
                    {
                        result.SkipReason = "gitignore";
                        return result;
                    }

                    List<ChangeCandidate> ranked = RankCandidates(inputs);
                    string text = Render(inputs, ranked);

                    string dir = Path.Combine(repo, DiagnosticsFolderName);
                    Directory.CreateDirectory(dir);
                    string fileName = UniqueFileName(dir, ReportFileName(inputs));
                    File.WriteAllText(Path.Combine(dir, fileName), text, new UTF8Encoding(false));

                    values[key] = DateTime.UtcNow.Ticks.ToString(Inv);
                    Prune(values);
                    dedupe.Save(values);

                    result.Written = true;
                    result.RelativePath = DiagnosticsFolderName + "\\" + fileName;
                }
            }
            catch (Exception ex)
            {
                result.Written = false;
                result.RelativePath = null;
                result.Error = ex.GetType().Name + ": " + Scrub(ex.Message, inputs == null ? null : inputs.SensitiveNames);
            }
            return result;
        }

        private static string UniqueFileName(string dir, string name)
        {
            if (!File.Exists(Path.Combine(dir, name))) return name;
            string stem = name.Substring(0, name.Length - ".md".Length);
            for (int n = 2; n < 10000; n++)
            {
                string candidate = stem + "-" + n.ToString(Inv) + ".md";
                if (!File.Exists(Path.Combine(dir, candidate))) return candidate;
            }
            return stem + "-" + DateTime.UtcNow.Ticks.ToString(Inv) + ".md";
        }

        private static void Prune(Dictionary<string, string> values)
        {
            if (values.Count <= MaxDedupeEntries) return;
            List<string> keys = new List<string>(values.Keys);
            keys.Sort(delegate(string a, string b)
            {
                return ParseTicks(values[a]).CompareTo(ParseTicks(values[b]));
            });
            int remove = values.Count - MaxDedupeEntries;
            for (int i = 0; i < remove && i < keys.Count; i++) values.Remove(keys[i]);
        }

        private static long ParseTicks(string raw)
        {
            long ticks;
            return long.TryParse(raw, NumberStyles.Integer, Inv, out ticks) ? ticks : 0L;
        }

        // ---------- Real defaults (MainWindow only; tests must never call these) ----------

        internal static string DefaultStartDir()
        {
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        internal static string DefaultStoredRepoPath()
        {
            try
            {
                return Path.Combine(Path.GetDirectoryName(Games.SettingsPath), StoredRepoFileName);
            }
            catch (Exception)
            {
                return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxMultiLauncher"), StoredRepoFileName);
            }
        }

        internal static string DefaultDedupePath()
        {
            try
            {
                return Path.Combine(Path.GetDirectoryName(Games.SettingsPath), DedupeFileName);
            }
            catch (Exception)
            {
                return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxMultiLauncher"), DedupeFileName);
            }
        }

        internal static string DefaultRobloxLogsFolder()
        {
            try
            {
                return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox"), "logs");
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
