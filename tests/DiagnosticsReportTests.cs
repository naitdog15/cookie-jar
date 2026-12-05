using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RbxMulti
{
    // Temp folders only. Never calls RobloxChangeReport.Default* and never walks up from the test exe.
    internal static class DiagnosticsReportTests
    {
        private sealed class MemoryStore : IRobloxHealthStore
        {
            public Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.Ordinal);

            public Dictionary<string, string> Load()
            {
                return new Dictionary<string, string>(Data, StringComparer.Ordinal);
            }

            public void Save(Dictionary<string, string> values)
            {
                Data = new Dictionary<string, string>(values, StringComparer.Ordinal);
            }
        }

        private static readonly DateTime Now = new DateTime(2026, 12, 5, 12, 0, 0);

        internal static void Run(Action<string, bool> check)
        {
            DiscoveryAcceptsRealShapedRepo(check);
            DiscoveryRejectsRepoWithoutRemote(check);
            DiscoveryRejectsMissingMarkers(check);
            DiscoveryAcceptsGitFileWorktree(check);
            DiscoveryRejectsPlainFolder(check);
            FindRepoPicksNestedInnerRepo(check);
            FindRepoFromInsideRepoStoresPath(check);
            FindRepoFallsBackToValidStoredPath(check);
            FindRepoRejectsStoredNonRepo(check);
            ScrubRemovesCredentialLines(check);
            ScrubMasksSecretsAndNames(check);
            ScrubLeavesBenignLines(check);
            InstallerParsesRelaunchAndChannel(check);
            InstallerWithoutRelaunchHasNoVersion(check);
            InstallerNewestFilePicked(check);
            InstallerOldAndMissingFolderIgnored(check);
            RankRenamedObjects(check);
            RankCloseFailed(check);
            RankNamesUnreadable(check);
            RankChannelBuild(check);
            RankHandoffRetry(check);
            RankLocator(check);
            RankNewMechanism(check);
            RankPlayUi(check);
            RankAtMostSix(check);
            RenderHasHeadingsAndSurvivesScrub(check);
            RenderHidesSecrets(check);
            RenderUsesCrlfOnly(check);
            WriteFirstWriteCreatesReportAndIgnore(check);
            WriteSecondSameBuildIsDuplicate(check);
            WriteDifferentKindWritesAgain(check);
            WriteNonRepoCreatesNothing(check);
            EnsureGitIgnoredFixesMissingNewlineOnce(check);
            DedupeKeyUnknownBuildIsDated(check);
            DedupeKeyHasNoEquals(check);
        }

        // ---------- helpers ----------

        private static string NewRoot()
        {
            return Path.Combine(Path.GetTempPath(), "CookieJar.DiagTests." + Guid.NewGuid().ToString("N"));
        }

        private static void Cleanup(string root)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch (Exception)
            {
                // Temp cleanup is best effort.
            }
        }

        private static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static void MakeFakeRepo(string dir, bool withRemote, bool withBuild, bool withVersion, bool gitAsFile)
        {
            string config = withRemote
                ? "[remote \"origin\"]\r\n\turl = https://github.com/naitdog15/cookie-jar.git\r\n"
                : "[core]\r\n\tbare = false\r\n";
            Directory.CreateDirectory(dir);
            if (gitAsFile)
            {
                Write(Path.Combine(dir, ".git"), "gitdir: gitmeta\r\n");
                Write(Path.Combine(dir, "gitmeta", "config"), config);
            }
            else
            {
                Write(Path.Combine(dir, ".git", "config"), config);
            }
            if (withBuild) Write(Path.Combine(dir, "build.ps1"), "# fake\r\n");
            if (withVersion) Write(Path.Combine(dir, "VERSION"), "1.0.0");
            Write(Path.Combine(dir, "src", "RobloxHealth.cs"), "");
        }

        private static RobloxChangeInputs Inputs(RobloxHealthKind kind)
        {
            RobloxChangeInputs x = new RobloxChangeInputs();
            x.Kind = kind;
            x.NoticeLevel = "Warning";
            x.NoticeText = "Roblox changed how single instances work.";
            x.BuildKey = "version-abc";
            x.Outcome = LaunchOutcome.Ok;
            x.AppVersion = "1.1.1";
            x.PlayerExeFolderName = "version-abc";
            x.NowLocal = Now;
            return x;
        }

        private static string Top(List<ChangeCandidate> ranked)
        {
            return ranked.Count == 0 ? "(none)" : ranked[0].Id;
        }

        private static bool HasInspect(List<ChangeCandidate> ranked, string id, string fragment)
        {
            foreach (ChangeCandidate c in ranked)
            {
                if (c.Id != id) continue;
                foreach (string line in c.Inspect)
                    if (line.IndexOf(fragment, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        // ---------- discovery ----------

        private static void DiscoveryAcceptsRealShapedRepo(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "good");
                MakeFakeRepo(repo, true, true, true, false);
                check("discovery: real-shaped fake repo accepted", RobloxChangeReport.IsCookieJarRepo(repo));
            }
            finally { Cleanup(root); }
        }

        private static void DiscoveryRejectsRepoWithoutRemote(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "noremote");
                MakeFakeRepo(repo, false, true, true, false);
                check("discovery: repo without remote url rejected", !RobloxChangeReport.IsCookieJarRepo(repo));
            }
            finally { Cleanup(root); }
        }

        private static void DiscoveryRejectsMissingMarkers(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string noBuild = Path.Combine(root, "nobuild");
                MakeFakeRepo(noBuild, true, false, true, false);
                check("discovery: missing build.ps1 rejected", !RobloxChangeReport.IsCookieJarRepo(noBuild));

                string noVersion = Path.Combine(root, "nover");
                MakeFakeRepo(noVersion, true, true, false, false);
                check("discovery: missing VERSION rejected", !RobloxChangeReport.IsCookieJarRepo(noVersion));

                string noGit = Path.Combine(root, "nogit");
                MakeFakeRepo(noGit, true, true, true, false);
                Directory.Delete(Path.Combine(noGit, ".git"), true);
                check("discovery: no .git rejected", !RobloxChangeReport.IsCookieJarRepo(noGit));
            }
            finally { Cleanup(root); }
        }

        private static void DiscoveryAcceptsGitFileWorktree(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "worktree");
                MakeFakeRepo(repo, true, true, true, true);
                check("discovery: .git-as-file worktree accepted", RobloxChangeReport.IsCookieJarRepo(repo));
            }
            finally { Cleanup(root); }
        }

        private static void DiscoveryRejectsPlainFolder(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string plain = Path.Combine(root, "plain");
                Directory.CreateDirectory(plain);
                check("discovery: plain temp folder rejected", !RobloxChangeReport.IsCookieJarRepo(plain));
            }
            finally { Cleanup(root); }
        }

        private static void FindRepoPicksNestedInnerRepo(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string outer = Path.Combine(root, "outer");
                MakeFakeRepo(outer, false, true, true, false);
                string inner = Path.Combine(outer, "cookie-jar");
                MakeFakeRepo(inner, true, true, true, false);
                string bin = Path.Combine(outer, "bin");
                Directory.CreateDirectory(bin);
                string found = RobloxChangeReport.FindRepo(bin, Path.Combine(root, "stored", "diagnostics-repo.path"));
                check("find: nested layout returns inner cookie-jar, not outer",
                    found != null && string.Equals(found, Path.GetFullPath(inner), StringComparison.OrdinalIgnoreCase));
            }
            finally { Cleanup(root); }
        }

        private static void FindRepoFromInsideRepoStoresPath(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "good");
                MakeFakeRepo(repo, true, true, true, false);
                string src = Path.Combine(repo, "src");
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                string found = RobloxChangeReport.FindRepo(src, stored);
                check("find: startDir inside good repo returns that repo",
                    found != null && string.Equals(found, Path.GetFullPath(repo), StringComparison.OrdinalIgnoreCase));
                check("find: walk-up hit writes the stored repo path",
                    File.Exists(stored) && File.ReadAllText(stored).Trim() == Path.GetFullPath(repo));
            }
            finally { Cleanup(root); }
        }

        private static void FindRepoFallsBackToValidStoredPath(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "good");
                MakeFakeRepo(repo, true, true, true, false);
                string nothing = Path.Combine(root, "nothing");
                Directory.CreateDirectory(nothing);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                Write(stored, Path.GetFullPath(repo) + "\r\n");
                string found = RobloxChangeReport.FindRepo(nothing, stored);
                check("find: walk-up failure falls back to valid stored path",
                    found != null && string.Equals(found, Path.GetFullPath(repo), StringComparison.OrdinalIgnoreCase));
            }
            finally { Cleanup(root); }
        }

        private static void FindRepoRejectsStoredNonRepo(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string plain = Path.Combine(root, "plain");
                Directory.CreateDirectory(plain);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                Write(stored, Path.GetFullPath(plain) + "\r\n");
                check("find: stored path pointing at non-repo returns null", RobloxChangeReport.FindRepo(plain, stored) == null);
            }
            finally { Cleanup(root); }
        }

        // ---------- scrub ----------

        private static void ScrubRemovesCredentialLines(Action<string, bool> check)
        {
            string a = RobloxChangeReport.Scrub(".ROBLOSECURITY=_|WARNING:-DO-NOT-SHARE-THIS.--|_ABCDEF\r\nkeep this\r\n", null);
            check("scrub: .ROBLOSECURITY line removed", a.IndexOf("ABCDEF", StringComparison.Ordinal) < 0 && a.Contains("keep this"));
            string b = RobloxChangeReport.Scrub("Cookie: abc123secret", null);
            check("scrub: Cookie: line removed", b.IndexOf("abc123secret", StringComparison.Ordinal) < 0);
            string c = RobloxChangeReport.Scrub("x-csrf-token: deadbeef", null);
            check("scrub: x-csrf-token line removed", c.IndexOf("deadbeef", StringComparison.Ordinal) < 0);
            string d = RobloxChangeReport.Scrub("Authorization: Bearer eyJhbGciOi.payload.sig", null);
            check("scrub: Authorization Bearer line removed", d.IndexOf("eyJhbGciOi", StringComparison.Ordinal) < 0);
            string e = RobloxChangeReport.Scrub("authenticationticket=TICKETVALUE", null);
            check("scrub: authenticationticket= line removed", e.IndexOf("TICKETVALUE", StringComparison.Ordinal) < 0);
            string f = RobloxChangeReport.Scrub("roblox-player:1+launchmode:play+gameinfo:SECRETTICKET+launchtime:1", null);
            check("scrub: roblox-player gameinfo line removed", f.IndexOf("SECRETTICKET", StringComparison.Ordinal) < 0);
            string g = RobloxChangeReport.Scrub("--ticket SECRETTICKET2", null);
            check("scrub: --ticket argument removed", g.IndexOf("SECRETTICKET2", StringComparison.Ordinal) < 0);
        }

        private static void ScrubMasksSecretsAndNames(Action<string, bool> check)
        {
            string opaque = new string('A', 30) + new string('b', 30);
            string h = RobloxChangeReport.Scrub(opaque, null);
            check("scrub: 60-character opaque string becomes [redacted]", h.Contains("[redacted]") && h.IndexOf("AAAA", StringComparison.Ordinal) < 0);

            string i = RobloxChangeReport.Scrub("C:\\Users\\brenn\\AppData\\Local\\Roblox\\logs", null);
            check("scrub: Windows user path masked", i.Contains("%USERPROFILE%") && i.IndexOf("brenn", StringComparison.OrdinalIgnoreCase) < 0);

            List<string> names = new List<string>();
            names.Add("CoolKid123");
            names.Add("Cool");
            string j = RobloxChangeReport.Scrub("Retrying CoolKid123 once", names);
            check("scrub: account name longest first becomes [account]",
                j.Contains("[account]") && j.IndexOf("CoolKid", StringComparison.Ordinal) < 0 && j.IndexOf("Cool", StringComparison.Ordinal) < 0);
            string k = RobloxChangeReport.Scrub("retrying coolkid123 once", names);
            check("scrub: account name matched case-insensitively", k.IndexOf("coolkid123", StringComparison.OrdinalIgnoreCase) < 0);

            List<string> ids = new List<string>();
            ids.Add("123456789");
            string l = RobloxChangeReport.Scrub("user 123456789 here", ids);
            check("scrub: numeric user id becomes [account-id]", l.Contains("[account-id]") && l.IndexOf("123456789", StringComparison.Ordinal) < 0);

            List<string> shortNames = new List<string>();
            shortNames.Add("on");
            check("scrub: names shorter than 3 characters ignored", RobloxChangeReport.Scrub("on", shortNames) == "on");

            string m = RobloxChangeReport.Scrub("sid S-1-5-21-1111111111-2222222222-3333333333-1001 end", null);
            check("scrub: SID becomes [sid]", m.Contains("[sid]") && m.IndexOf("1111111111", StringComparison.Ordinal) < 0);

            string n = RobloxChangeReport.Scrub("mail someone@example.com now", null);
            check("scrub: email becomes [email]", n.Contains("[email]") && n.IndexOf("someone@", StringComparison.Ordinal) < 0);

            string o = RobloxChangeReport.Scrub("browsertrackerid:123456", null);
            check("scrub: browsertrackerid value becomes [id]", o == "browsertrackerid:[id]");
        }

        private static void ScrubLeavesBenignLines(Action<string, bool> check)
        {
            check("scrub: benign line unchanged", RobloxChangeReport.Scrub("Roblox build version-abc started", null) == "Roblox build version-abc started");
        }

        // ---------- installer log ----------

        private static void InstallerParsesRelaunchAndChannel(Action<string, bool> check)
        {
            InstallerLogFacts f = RobloxChangeReport.ParseInstallerLogText(
                "12:00:01 start RobloxPlayerInstaller.exe -relaunch version-0123abcd -channel zbeta --quiet end");
            check("installer: parses -relaunch version and -channel",
                f != null && f.VersionName == "version-0123abcd" && f.Channel == "zbeta");
        }

        private static void InstallerWithoutRelaunchHasNoVersion(Action<string, bool> check)
        {
            InstallerLogFacts f = RobloxChangeReport.ParseInstallerLogText("RobloxPlayerInstaller.exe -channel zbeta");
            check("installer: text without -relaunch has null VersionName", f != null && f.VersionName == null);
        }

        private static void InstallerNewestFilePicked(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string logs = Path.Combine(root, "logs");
                DateTime nowUtc = DateTime.UtcNow;
                string older = Path.Combine(logs, "RobloxPlayerInstaller-old.log");
                string newer = Path.Combine(logs, "RobloxPlayerInstaller-new.log");
                Write(older, "x -relaunch version-aaa111\r\n");
                Write(newer, "x -relaunch version-bbb222 -channel zbeta\r\n");
                File.SetLastWriteTimeUtc(older, nowUtc.AddMinutes(-10));
                File.SetLastWriteTimeUtc(newer, nowUtc.AddMinutes(-1));

                InstallerLogFacts f = RobloxChangeReport.ReadNewestInstallerLog(logs, nowUtc.AddHours(-1));
                check("installer: newest *Installer*.log picked",
                    f != null && f.VersionName == "version-bbb222" && f.FileName == "RobloxPlayerInstaller-new.log");
                check("installer: FileName has no directory",
                    f != null && f.FileName.IndexOf('\\') < 0 && f.FileName.IndexOf('/') < 0);
            }
            finally { Cleanup(root); }
        }

        private static void InstallerOldAndMissingFolderIgnored(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string logs = Path.Combine(root, "logs");
                string file = Path.Combine(logs, "RobloxPlayerInstaller.log");
                Write(file, "x -relaunch version-old999\r\n");
                DateTime nowUtc = DateTime.UtcNow;
                File.SetLastWriteTimeUtc(file, nowUtc.AddHours(-2));
                check("installer: file older than notBeforeUtc ignored",
                    RobloxChangeReport.ReadNewestInstallerLog(logs, nowUtc.AddHours(-1)) == null);
                check("installer: missing folder returns null",
                    RobloxChangeReport.ReadNewestInstallerLog(Path.Combine(root, "missing"), nowUtc.AddHours(-1)) == null);
            }
            finally { Cleanup(root); }
        }

        // ---------- ranking ----------

        private static void RankRenamedObjects(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.MechanismChanged);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\ROBLOX_singletonMutex2");
            List<ChangeCandidate> r = RobloxChangeReport.RankCandidates(x);
            check("rank: look-alike name ranks renamed-objects first", Top(r) == "renamed-objects");
            check("rank: renamed-objects inspects IsSingletonHandle", HasInspect(r, "renamed-objects", "IsSingletonHandle"));
        }

        private static void RankCloseFailed(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.MechanismChanged);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\" + RobloxChangeReport.ExpectedMutexName);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\" + RobloxChangeReport.ExpectedEventName);
            check("rank: expected names present ranks close-failed first", Top(RobloxChangeReport.RankCandidates(x)) == "close-failed");
        }

        private static void RankNamesUnreadable(Action<string, bool> check)
        {
            check("rank: no names ranks names-unreadable first",
                Top(RobloxChangeReport.RankCandidates(Inputs(RobloxHealthKind.MechanismChanged))) == "names-unreadable");
        }

        private static void RankChannelBuild(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.UpdateHandOff);
            x.Installer = new InstallerLogFacts();
            x.Installer.VersionName = "version-abc";
            x.Installer.Channel = "zbeta";
            List<ChangeCandidate> r = RobloxChangeReport.RankCandidates(x);
            check("rank: non-default channel ranks channel-build first", Top(r) == "channel-build");
            check("rank: channel-build inspects BuildLaunchUri", HasInspect(r, "channel-build", "BuildLaunchUri"));
        }

        private static void RankHandoffRetry(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.UpdateHandOff);
            x.LostExistingClient = true;
            check("rank: lost client on hand-off with default channel ranks handoff-retry first",
                Top(RobloxChangeReport.RankCandidates(x)) == "handoff-retry");
        }

        private static void RankLocator(Action<string, bool> check)
        {
            check("rank: PlayerMissing ranks locator first",
                Top(RobloxChangeReport.RankCandidates(Inputs(RobloxHealthKind.PlayerMissing))) == "locator");
        }

        private static void RankNewMechanism(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.ExistingClientClosed);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\" + RobloxChangeReport.ExpectedMutexName);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\" + RobloxChangeReport.ExpectedEventName);
            check("rank: ExistingClientClosed with expected names ranks new-mechanism first",
                Top(RobloxChangeReport.RankCandidates(x)) == "new-mechanism");
        }

        private static void RankPlayUi(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.RobloxUpdated);
            x.Outcome = LaunchOutcome.TimedOut;
            List<ChangeCandidate> r = RobloxChangeReport.RankCandidates(x);
            bool inTopTwo = r.Count > 0 && r[0].Id == "play-ui" || r.Count > 1 && r[1].Id == "play-ui";
            check("rank: RobloxUpdated with TimedOut includes play-ui in top 2", inTopTwo);
        }

        private static void RankAtMostSix(Action<string, bool> check)
        {
            bool ok = true;
            foreach (RobloxHealthKind kind in Enum.GetValues(typeof(RobloxHealthKind)))
            {
                RobloxChangeInputs x = Inputs(kind);
                x.Outcome = LaunchOutcome.TimedOut;
                if (RobloxChangeReport.RankCandidates(x).Count > 6) ok = false;
            }
            check("rank: never more than 6 candidates", ok);
            check("rank: null inputs give an empty list", RobloxChangeReport.RankCandidates(null).Count == 0);
        }

        // ---------- render ----------

        private static void RenderHasHeadingsAndSurvivesScrub(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.MechanismChanged);
            x.NamedObjectsSeen.Add("\\Sessions\\1\\BaseNamedObjects\\ROBLOX_singletonMutex2");
            x.LauncherLogText = "Roblox launch started\r\n";
            string doc = RobloxChangeReport.Render(x, RobloxChangeReport.RankCandidates(x));
            check("render: contains report title", doc.Contains("# Roblox change report"));
            check("render: contains Notice heading", doc.Contains("## Notice"));
            check("render: contains Single-instance objects heading", doc.Contains("## Single-instance objects"));
            check("render: contains Candidate causes heading", doc.Contains("## Candidate causes"));
            check("render: contains launcher heading", doc.Contains("## Recent launcher.log lines"));
            check("render: contains Cookie Jar version", doc.Contains("Cookie Jar version"));
            string survived = RobloxChangeReport.Scrub(doc, x.SensitiveNames);
            check("render: every heading survives the defensive scrub pass",
                survived.Contains("# Roblox change report") && survived.Contains("## Notice")
                && survived.Contains("## Single-instance objects") && survived.Contains("## Candidate causes")
                && survived.Contains("## Recent launcher.log lines"));
        }

        private static void RenderHidesSecrets(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.UpdateHandOff);
            x.SensitiveNames.Add("CoolKid123");
            x.LauncherLogText = "Cookie: abc123secret\r\n"
                + "roblox-player:1+launchmode:play+gameinfo:SECRETTICKET+launchtime:1\r\n"
                + "Roblox launch for CoolKid123 started\r\n";
            string doc = RobloxChangeReport.Render(x, RobloxChangeReport.RankCandidates(x));
            check("render: no cookie or ticket secret in output",
                doc.IndexOf("abc123secret", StringComparison.Ordinal) < 0 && doc.IndexOf("SECRETTICKET", StringComparison.Ordinal) < 0);
            check("render: no account name in output", doc.IndexOf("CoolKid123", StringComparison.Ordinal) < 0);
        }

        private static void RenderUsesCrlfOnly(Action<string, bool> check)
        {
            RobloxChangeInputs x = Inputs(RobloxHealthKind.PlayerMissing);
            x.NoticeText = "Line one.\nLine two.";
            string doc = RobloxChangeReport.Render(x, RobloxChangeReport.RankCandidates(x));
            bool bare = false;
            for (int i = 0; i < doc.Length; i++)
            {
                if (doc[i] == '\n' && (i == 0 || doc[i - 1] != '\r')) bare = true;
            }
            check("render: uses CRLF line endings only", !bare && doc.Contains("\r\n"));
        }

        // ---------- write and dedupe ----------

        private static void WriteFirstWriteCreatesReportAndIgnore(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "repo");
                MakeFakeRepo(repo, true, true, true, false);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                MemoryStore store = new MemoryStore();
                RobloxChangeWriteResult r = RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.RobloxUpdated), repo, stored, store);
                check("write: first write succeeds", r.Written && r.Error == null);
                check("write: report file exists under repo diagnostics",
                    r.RelativePath != null && File.Exists(Path.Combine(repo, r.RelativePath)));
                string ignore = File.ReadAllText(Path.Combine(repo, ".gitignore"));
                check("write: repo .gitignore has diagnostics/ line", ignore.Split('\n')[0].Trim() == "diagnostics/" || ignore.Contains("\r\ndiagnostics/\r\n") || ignore.StartsWith("diagnostics/"));
            }
            finally { Cleanup(root); }
        }

        private static void WriteSecondSameBuildIsDuplicate(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "repo");
                MakeFakeRepo(repo, true, true, true, false);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                MemoryStore store = new MemoryStore();
                RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.RobloxUpdated), repo, stored, store);
                int before = Directory.GetFiles(Path.Combine(repo, "diagnostics")).Length;
                RobloxChangeWriteResult again = RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.RobloxUpdated), repo, stored, store);
                int after = Directory.GetFiles(Path.Combine(repo, "diagnostics")).Length;
                check("write: same kind and build is duplicate", again.SkipReason == "duplicate" && !again.Written);
                check("write: duplicate creates no new file", before == 1 && after == 1);
            }
            finally { Cleanup(root); }
        }

        private static void WriteDifferentKindWritesAgain(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string repo = Path.Combine(root, "repo");
                MakeFakeRepo(repo, true, true, true, false);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                MemoryStore store = new MemoryStore();
                RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.RobloxUpdated), repo, stored, store);
                RobloxChangeWriteResult other = RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.MechanismChanged), repo, stored, store);
                check("write: same build different kind writes a second file",
                    other.Written && Directory.GetFiles(Path.Combine(repo, "diagnostics")).Length == 2);
            }
            finally { Cleanup(root); }
        }

        private static void WriteNonRepoCreatesNothing(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                string plain = Path.Combine(root, "plain");
                Directory.CreateDirectory(plain);
                string stored = Path.Combine(root, "stored", "diagnostics-repo.path");
                Write(stored, "");
                RobloxChangeWriteResult r = RobloxChangeReport.TryWrite(Inputs(RobloxHealthKind.RobloxUpdated), plain, stored, new MemoryStore());
                check("write: non-repo gives no-repo skip", r.SkipReason == "no-repo" && !r.Written);
                bool any = Directory.Exists(root) && Directory.GetDirectories(root, "diagnostics", SearchOption.AllDirectories).Length > 0;
                check("write: non-repo creates no diagnostics folder anywhere under temp root", !any);
            }
            finally { Cleanup(root); }
        }

        private static void EnsureGitIgnoredFixesMissingNewlineOnce(Action<string, bool> check)
        {
            string root = NewRoot();
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, ".gitignore"), "bin/\r\nlast", new UTF8Encoding(false));
                bool first = RobloxChangeReport.EnsureGitIgnored(root);
                bool second = RobloxChangeReport.EnsureGitIgnored(root);
                string text = File.ReadAllText(Path.Combine(root, ".gitignore"));
                check("gitignore: missing trailing newline gets CRLF then diagnostics/ once",
                    first && second && text == "bin/\r\nlast\r\ndiagnostics/\r\n");
            }
            finally { Cleanup(root); }
        }

        private static void DedupeKeyUnknownBuildIsDated(Action<string, bool> check)
        {
            string key = RobloxChangeReport.DedupeKey(RobloxHealthKind.PlayerMissing, "unknown", Now);
            check("dedupe: unknown build key contains the local date", key.Contains("20261205"));
            string nullKey = RobloxChangeReport.DedupeKey(RobloxHealthKind.PlayerMissing, null, Now);
            check("dedupe: null build key also dated", nullKey.Contains("20261205"));
        }

        private static void DedupeKeyHasNoEquals(Action<string, bool> check)
        {
            bool ok = true;
            foreach (RobloxHealthKind kind in Enum.GetValues(typeof(RobloxHealthKind)))
            {
                if (RobloxChangeReport.DedupeKey(kind, "version-abc=1", Now).IndexOf('=') >= 0) ok = false;
                if (RobloxChangeReport.DedupeKey(kind, null, Now).IndexOf('=') >= 0) ok = false;
            }
            check("dedupe: key contains no '='", ok);
        }
    }
}
