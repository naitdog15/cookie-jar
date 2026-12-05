using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RbxMulti
{
    // Fakes and fixtures only: no file (except one temp file), registry, process or network access.
    internal static class RobloxHealthTests
    {
        private sealed class MemoryStore : IRobloxHealthStore
        {
            public Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.Ordinal);
            public int Saves;

            public Dictionary<string, string> Load()
            {
                return new Dictionary<string, string>(Data, StringComparer.Ordinal);
            }

            public void Save(Dictionary<string, string> values)
            {
                Saves++;
                Data = new Dictionary<string, string>(values, StringComparer.Ordinal);
            }
        }

        private static LaunchObservation Obs(LaunchOutcome outcome, string build, bool singletonClosed, int others)
        {
            LaunchObservation o = new LaunchObservation();
            o.Outcome = outcome;
            o.BuildKey = build;
            o.SingletonClosed = singletonClosed;
            o.OtherClientsRunning = others;
            return o;
        }

        private static readonly DateTime Now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        internal static void Run(Action<string, bool> check)
        {
            OkWithSingletonAndOtherRecordsKnownGood(check);
            OkWithoutOtherClientsIsNotRecorded(check);
            KnownGoodCapsAtFiveAndReRecordMovesToFront(check);
            NewBuildAfterKnownGoodNotifiesOncePerBuild(check);
            NoRobloxUpdatedNoticeOnFirstUse(check);
            InstallerHandOffNotifiesAndDedupesPerBuild(check);
            ExistingClientClosedAndHandOffPrecedence(check);
            MechanismChangedWithNamedObjects(check);
            MechanismChangedOnTimeoutAndNotWithoutOthers(check);
            PlayerMissingShownOncePerMonitor(check);
            DedupeSurvivesNewMonitorOnSameStore(check);
            FormatNamedObjectsCapsAtFifteen(check);
            ShouldCheckForAppUpdateRules(check);
            DescribeBuildFixtures(check);
            FileStoreRoundTrip(check);
            EvaluateNullReturnsNull(check);
        }

        private static void OkWithSingletonAndOtherRecordsKnownGood(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            RobloxHealthNotice n = m.Evaluate(Obs(LaunchOutcome.Ok, "version-a (1)", true, 1));
            check("Ok with singleton closed and one other client returns no notice", n == null);
            check("Ok with singleton closed and one other client makes the build LastKnownGood", "version-a (1)".Equals(m.LastKnownGood));
        }

        private static void OkWithoutOtherClientsIsNotRecorded(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            m.Evaluate(Obs(LaunchOutcome.Ok, "version-a", true, 0));
            check("Ok with singleton closed and zero other clients is not recorded as known-good", m.LastKnownGood == null);
        }

        private static void KnownGoodCapsAtFiveAndReRecordMovesToFront(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            for (int i = 1; i <= 7; i++)
            {
                m.Evaluate(Obs(LaunchOutcome.Ok, "v" + i, true, 1));
            }
            List<string> list = m.KnownGoodBuilds();
            check("known-good list caps at five entries", list.Count == 5);
            check("known-good list keeps most recent build first after cap", list.Count == 5 && list[0] == "v7" && list[4] == "v3");

            m.Evaluate(Obs(LaunchOutcome.Ok, "v4", true, 1));
            list = m.KnownGoodBuilds();
            check("re-recording a known-good build moves it to the front", list.Count == 5 && list[0] == "v4" && list[1] == "v7");
        }

        private static void NewBuildAfterKnownGoodNotifiesOncePerBuild(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            m.Evaluate(Obs(LaunchOutcome.Ok, "version-a (1)", true, 1));
            RobloxHealthNotice n = m.Evaluate(Obs(LaunchOutcome.Ok, "version-b (2)", true, 0));
            check("new build after known-good gives a RobloxUpdated notice", n != null && n.Kind == RobloxHealthKind.RobloxUpdated);
            check("RobloxUpdated notice is Info level", n != null && n.Level == "Info");
            check("RobloxUpdated text names the previous and the new build",
                n != null && n.Text.Contains("version-a (1)") && n.Text.Contains("version-b (2)"));
            check("RobloxUpdated notice carries the previous build key", n != null && n.PreviousBuildKey == "version-a (1)" && n.BuildKey == "version-b (2)");
            RobloxHealthNotice again = m.Evaluate(Obs(LaunchOutcome.Ok, "version-b (2)", true, 0));
            check("the same build again gives no second RobloxUpdated notice", again == null);
        }

        private static void NoRobloxUpdatedNoticeOnFirstUse(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            RobloxHealthNotice n = m.Evaluate(Obs(LaunchOutcome.Ok, "version-new", true, 0));
            check("first use with an empty known-good list shows no RobloxUpdated notice", n == null);
        }

        private static void InstallerHandOffNotifiesAndDedupesPerBuild(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation hand = Obs(LaunchOutcome.RobloxUpdating, "version-c", false, 0);
            hand.InstallerHandOff = true;
            RobloxHealthNotice n = m.Evaluate(hand);
            check("installer hand-off gives an UpdateHandOff Warning", n != null && n.Kind == RobloxHealthKind.UpdateHandOff && n.Level == "Warning");
            check("installer hand-off text says Cookie Jar never closes the installer", n != null && n.Text.Contains("never closes"));
            check("installer hand-off for the same build is not repeated", m.Evaluate(hand) == null);

            LaunchObservation other = Obs(LaunchOutcome.RobloxUpdating, "version-d", false, 0);
            other.InstallerHandOff = true;
            RobloxHealthNotice n2 = m.Evaluate(other);
            check("installer hand-off for a different build notifies again", n2 != null && n2.Kind == RobloxHealthKind.UpdateHandOff);
        }

        private static void ExistingClientClosedAndHandOffPrecedence(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation lost = Obs(LaunchOutcome.MultiInstanceFailed, "version-e", false, 1);
            lost.LostExistingPid = 4242;
            lost.NamedObjectsSeen = new List<string> { "ROBLOX_newMutex" };
            RobloxHealthNotice n = m.Evaluate(lost);
            check("MultiInstanceFailed with a lost existing pid gives ExistingClientClosed", n != null && n.Kind == RobloxHealthKind.ExistingClientClosed);
            check("ExistingClientClosed text contains the lost PID", n != null && n.Text.Contains("4242"));
            check("ExistingClientClosed text contains the named objects", n != null && n.Text.Contains("ROBLOX_newMutex"));

            RobloxHealthMonitor m2 = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation handLost = Obs(LaunchOutcome.MultiInstanceFailed, "version-f", false, 1);
            handLost.LostExistingPid = 4242;
            handLost.InstallerHandOff = true;
            RobloxHealthNotice n2 = m2.Evaluate(handLost);
            check("installer hand-off with a lost pid gives UpdateHandOff instead", n2 != null && n2.Kind == RobloxHealthKind.UpdateHandOff);
        }

        private static void MechanismChangedWithNamedObjects(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation named = Obs(LaunchOutcome.Ok, "version-g", false, 2);
            named.NamedObjectsSeen = new List<string> { "ROBLOX_newMutex" };
            RobloxHealthNotice n = m.Evaluate(named);
            check("Ok without a singleton close while two clients run gives MechanismChanged", n != null && n.Kind == RobloxHealthKind.MechanismChanged);
            check("MechanismChanged text contains the named objects", n != null && n.Text.Contains("ROBLOX_newMutex"));

            RobloxHealthMonitor m2 = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation none = Obs(LaunchOutcome.Ok, "version-h", false, 2);
            RobloxHealthNotice n2 = m2.Evaluate(none);
            check("MechanismChanged text says none could be read when no names were seen", n2 != null && n2.Text.Contains("none could be read"));
        }

        private static void MechanismChangedOnTimeoutAndNotWithoutOthers(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            RobloxHealthNotice timedOut = m.Evaluate(Obs(LaunchOutcome.TimedOut, "version-i", false, 1));
            check("TimedOut without a singleton close does not raise a mechanism alarm (slow starts are not updates)", timedOut == null);

            RobloxHealthMonitor m2 = new RobloxHealthMonitor(new MemoryStore());
            RobloxHealthNotice alone = m2.Evaluate(Obs(LaunchOutcome.Ok, "version-j", false, 0));
            check("Ok without a singleton close and no other clients is not MechanismChanged", alone == null || alone.Kind != RobloxHealthKind.MechanismChanged);
        }

        private static void PlayerMissingShownOncePerMonitor(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            LaunchObservation missing = new LaunchObservation();
            missing.PlayerMissing = true;
            RobloxHealthNotice n = m.Evaluate(missing);
            check("missing player gives a PlayerMissing notice", n != null && n.Kind == RobloxHealthKind.PlayerMissing);
            check("PlayerMissing notice does not suggest an app update check", n != null && !n.SuggestAppUpdateCheck);
            check("PlayerMissing notice is shown only once per monitor", m.Evaluate(missing) == null);
        }

        private static void DedupeSurvivesNewMonitorOnSameStore(Action<string, bool> check)
        {
            MemoryStore store = new MemoryStore();
            RobloxHealthMonitor m1 = new RobloxHealthMonitor(store);
            m1.Evaluate(Obs(LaunchOutcome.Ok, "version-a", true, 1));
            RobloxHealthNotice first = m1.Evaluate(Obs(LaunchOutcome.Ok, "version-b", true, 0));
            check("RobloxUpdated notice is produced by the first monitor", first != null && first.Kind == RobloxHealthKind.RobloxUpdated);

            RobloxHealthMonitor m2 = new RobloxHealthMonitor(store);
            check("a new monitor on the same store keeps the known-good list", m2.LastKnownGood == "version-a");
            check("a new monitor on the same store does not repeat RobloxUpdated", m2.Evaluate(Obs(LaunchOutcome.Ok, "version-b", true, 0)) == null);

            LaunchObservation hand = Obs(LaunchOutcome.RobloxUpdating, "version-h", false, 0);
            hand.InstallerHandOff = true;
            m1.Evaluate(hand);
            RobloxHealthMonitor m3 = new RobloxHealthMonitor(store);
            check("UpdateHandOff dedupe survives a new monitor on the same store", m3.Evaluate(hand) == null);
        }

        private static void FormatNamedObjectsCapsAtFifteen(Action<string, bool> check)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                names.Add("name" + i.ToString("D2", CultureInfo.InvariantCulture));
            }
            string text = RobloxHealthMonitor.FormatNamedObjects(names);
            check("FormatNamedObjects adds 'and 5 more' for twenty names", text.EndsWith(", and 5 more"));
            check("FormatNamedObjects keeps the first fifteen names", text.Contains("name14") && !text.Contains("name15"));
            check("FormatNamedObjects says none could be read for an empty list", RobloxHealthMonitor.FormatNamedObjects(new List<string>()) == "none could be read");
            check("FormatNamedObjects says none could be read for null", RobloxHealthMonitor.FormatNamedObjects(null) == "none could be read");
        }

        private static void ShouldCheckForAppUpdateRules(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            check("app update check is due initially", m.ShouldCheckForAppUpdate("version-a", Now));
            m.RecordAppUpdateCheck("version-a", Now);
            check("app update check is not repeated for the same build right after a record", !m.ShouldCheckForAppUpdate("version-a", Now));
            check("app update check is rate limited for a different build one hour later", !m.ShouldCheckForAppUpdate("version-b", Now.AddHours(1)));
            check("app update check is due for a different build six hours later", m.ShouldCheckForAppUpdate("version-b", Now.AddHours(6)));
            check("app update check is not repeated for the same build seven hours later", !m.ShouldCheckForAppUpdate("version-a", Now.AddHours(7)));

            RobloxHealthMonitor future = new RobloxHealthMonitor(new MemoryStore());
            future.RecordAppUpdateCheck("version-a", Now.AddDays(2));
            check("app update check is due when the recorded time is two days in the future", future.ShouldCheckForAppUpdate("version-b", Now));
        }

        private static void DescribeBuildFixtures(Action<string, bool> check)
        {
            check("DescribeBuild(null) is unknown", RobloxHealthMonitor.DescribeBuild(null) == "unknown");
            string described = RobloxHealthMonitor.DescribeBuild(@"C:\x\Versions\version-abc\RobloxPlayerBeta.exe");
            check("DescribeBuild of a missing file starts with the version folder name", described != null && described.StartsWith("version-abc", StringComparison.Ordinal));
        }

        private static void FileStoreRoundTrip(Action<string, bool> check)
        {
            string path = Path.Combine(Path.GetTempPath(), "CookieJar.HealthTests." + Guid.NewGuid().ToString("N") + ".settings");
            try
            {
                FileRobloxHealthStore missing = new FileRobloxHealthStore(path);
                check("constructing the file store does not create the file", !File.Exists(path));
                check("loading a missing file store path gives an empty dictionary", missing.Load().Count == 0);

                Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
                values["knowngood"] = "version-a (1)|version-b (2)";
                values["appcheck.utc"] = "634000000000000000";
                values["notified.RobloxUpdated"] = "version-c";
                missing.Save(values);

                FileRobloxHealthStore reopened = new FileRobloxHealthStore(path);
                Dictionary<string, string> loaded = reopened.Load();
                bool same = loaded.Count == values.Count;
                foreach (KeyValuePair<string, string> pair in values)
                {
                    string got;
                    if (!loaded.TryGetValue(pair.Key, out got) || got != pair.Value) same = false;
                }
                check("file store Save then Load in a new instance returns the same values", same);
            }
            finally
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception)
                {
                    // Temp file cleanup only.
                }
            }
        }

        private static void EvaluateNullReturnsNull(Action<string, bool> check)
        {
            RobloxHealthMonitor m = new RobloxHealthMonitor(new MemoryStore());
            check("Evaluate(null) returns null", m.Evaluate(null) == null);
        }
    }
}
