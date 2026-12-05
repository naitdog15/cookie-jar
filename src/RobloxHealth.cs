using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace RbxMulti
{
    /// <summary>Facts gathered during one LaunchAccount attempt. Filled by InstanceManager; read by RobloxHealthMonitor.</summary>
    internal sealed class LaunchObservation
    {
        public LaunchOutcome Outcome;
        public string PlayerExe;            // null when not resolved
        public string BuildKey;             // DescribePlayerBuild result; null when not resolved
        public bool PlayerMissing;
        public bool SingletonClosed;        // at least one singleton handle closed in the (final) new client
        public int ClosedCount;
        public int OtherClientsRunning;     // existing clients alive just before the start
        public int NewClientPid;
        public int LostExistingPid;         // 0 = none
        public bool InstallerHandOff;
        public List<string> NamedObjectsSeen = new List<string>();
    }

    internal enum RobloxHealthKind { RobloxUpdated, UpdateHandOff, MechanismChanged, ExistingClientClosed, PlayerMissing }

    internal sealed class RobloxHealthNotice
    {
        public RobloxHealthKind Kind;
        public string Level;          // "Info" or "Warning" (InfoBanner levels)
        public string Text;           // plain English, one paragraph
        public string BuildKey;       // never null ("unknown" fallback)
        public string PreviousBuildKey; // most recent known-good or null
        public bool SuggestAppUpdateCheck; // true for every kind except PlayerMissing
    }

    internal interface IRobloxHealthStore
    {
        Dictionary<string, string> Load();          // never null, never throws
        void Save(Dictionary<string, string> values); // never throws
    }

    /// <summary>key=value lines in a UTF-8 file. Missing or unreadable files load as empty.</summary>
    internal sealed class FileRobloxHealthStore : IRobloxHealthStore
    {
        private readonly string _path;

        internal FileRobloxHealthStore(string path)
        {
            _path = path;
        }

        public Dictionary<string, string> Load()
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return values;
                string[] lines = File.ReadAllLines(_path, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    if (raw == null) continue;
                    int eq = raw.IndexOf('=');
                    if (eq < 0) continue;
                    string key = raw.Substring(0, eq).Trim();
                    if (key.Length == 0) continue;
                    values[key] = raw.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
                // Unreadable file: start empty.
            }
            return values;
        }

        public void Save(Dictionary<string, string> values)
        {
            try
            {
                if (values == null || string.IsNullOrEmpty(_path)) return;
                string dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                List<string> keys = new List<string>(values.Keys);
                keys.Sort(StringComparer.Ordinal);
                List<string> lines = new List<string>();
                foreach (string key in keys)
                {
                    string value = values[key] ?? string.Empty;
                    lines.Add(key + "=" + value);
                }
                File.WriteAllLines(_path, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Health data is best effort.
            }
        }
    }

    /// <summary>
    /// Remembers which Roblox builds ran several games together, detects Roblox updates and
    /// single-instance changes from launch observations, and rate-limits the app update check.
    /// Persists through IRobloxHealthStore. Never throws from its public methods.
    /// </summary>
    internal sealed class RobloxHealthMonitor
    {
        internal const int MaxKnownGood = 5;
        internal static readonly TimeSpan AppUpdateCheckInterval = TimeSpan.FromHours(6);
        internal const string FileName = "roblox-health.settings";

        private const string UnknownBuild = "unknown";
        private const string KnownGoodKey = "knowngood";
        private const string AppCheckUtcKey = "appcheck.utc";
        private const string AppCheckBuildKey = "appcheck.build";
        private const string NotifiedRobloxUpdated = "notified.RobloxUpdated";
        private const string NotifiedUpdateHandOff = "notified.UpdateHandOff";
        private const string NotifiedMechanismChanged = "notified.MechanismChanged";
        private const string NotifiedExistingClientClosed = "notified.ExistingClientClosed";
        private const int MaxNamesShown = 15;

        private readonly IRobloxHealthStore _store;
        private readonly object _lock = new object();
        private Dictionary<string, string> _values;
        private bool _playerMissingShown;

        internal RobloxHealthMonitor(IRobloxHealthStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
        }

        internal static string DefaultStorePath()
        {
            try
            {
                return Path.Combine(Path.GetDirectoryName(Games.SettingsPath), FileName);
            }
            catch (Exception)
            {
                return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxMultiLauncher"), FileName);
            }
        }

        /// <summary>Version folder name plus file version, e.g. "version-abc (0.650.0.1)". "unknown" for null or empty. Never throws.</summary>
        internal static string DescribeBuild(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return UnknownBuild;
            string folder = UnknownBuild;
            try
            {
                string dir = Path.GetDirectoryName(exe);
                string name = string.IsNullOrEmpty(dir) ? null : Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(name)) folder = name;
            }
            catch (Exception)
            {
                folder = UnknownBuild;
            }

            string fileVersion = null;
            try
            {
                fileVersion = FileVersionInfo.GetVersionInfo(exe).FileVersion;
            }
            catch (Exception)
            {
                fileVersion = null;
            }
            if (!string.IsNullOrEmpty(fileVersion) && fileVersion.Trim().Length > 0)
            {
                return folder + " (" + fileVersion.Trim() + ")";
            }
            return folder;
        }

        /// <summary>Most recent first. A copy; never null.</summary>
        internal List<string> KnownGoodBuilds()
        {
            lock (_lock)
            {
                return ParseKnownGood();
            }
        }

        internal string LastKnownGood
        {
            get
            {
                List<string> list = KnownGoodBuilds();
                return list.Count > 0 ? list[0] : null;
            }
        }

        internal RobloxHealthNotice Evaluate(LaunchObservation obs)
        {
            if (obs == null) return null;
            try
            {
                lock (_lock)
                {
                    return EvaluateLocked(obs);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal bool ShouldCheckForAppUpdate(string buildKey, DateTime nowUtc)
        {
            lock (_lock)
            {
                string key = buildKey ?? UnknownBuild;
                if (string.Equals(GetValue(AppCheckBuildKey), key, StringComparison.Ordinal)) return false;

                DateTime lastUtc;
                if (!TryReadTicks(GetValue(AppCheckUtcKey), out lastUtc)) return true;
                if (lastUtc > nowUtc.AddDays(1)) return true;
                return nowUtc - lastUtc >= AppUpdateCheckInterval;
            }
        }

        internal void RecordAppUpdateCheck(string buildKey, DateTime nowUtc)
        {
            lock (_lock)
            {
                Values()[AppCheckUtcKey] = nowUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                Values()[AppCheckBuildKey] = buildKey ?? UnknownBuild;
                Save();
            }
        }

        /// <summary>"name1, name2, ... and N more" with at most 15 names. "none could be read" when empty.</summary>
        internal static string FormatNamedObjects(List<string> names)
        {
            if (names == null || names.Count == 0) return "none could be read";
            List<string> shown = new List<string>();
            for (int i = 0; i < names.Count && i < MaxNamesShown; i++)
            {
                shown.Add(names[i]);
            }
            string text = string.Join(", ", shown.ToArray());
            if (names.Count > MaxNamesShown)
            {
                text += ", and " + (names.Count - MaxNamesShown) + " more";
            }
            return text;
        }

        private RobloxHealthNotice EvaluateLocked(LaunchObservation obs)
        {
            string b = string.IsNullOrEmpty(obs.BuildKey) ? UnknownBuild : obs.BuildKey.Replace('|', '/');
            List<string> known = ParseKnownGood();
            string prev = known.Count > 0 ? known[0] : null;

            // 1. Player exe missing: once per app session.
            if (obs.PlayerMissing)
            {
                if (_playerMissingShown) return null;
                _playerMissingShown = true;
                return Make(RobloxHealthKind.PlayerMissing, "Warning",
                    "Cookie Jar could not find RobloxPlayerBeta.exe. Roblox may have moved, been uninstalled or be part-way through an update. Open Roblox once from the website so it finishes installing, then try again.",
                    b, prev);
            }

            // 2. The launch was handed to the Roblox installer.
            if (obs.InstallerHandOff)
            {
                return NotifyOnce(RobloxHealthKind.UpdateHandOff, NotifiedUpdateHandOff, b, prev, "Warning",
                    "Roblox has updated: build " + b + " handed the launch to the Roblox installer instead of starting the game. "
                    + "Cookie Jar waits for the installer to finish on its own (it never closes it) and retries once. "
                    + "If launches keep stopping here, Cookie Jar may need an update.");
            }

            // 3. Starting a game closed an existing game.
            if (obs.Outcome == LaunchOutcome.MultiInstanceFailed && obs.LostExistingPid != 0 && !obs.InstallerHandOff)
            {
                return NotifyOnce(RobloxHealthKind.ExistingClientClosed, NotifiedExistingClientClosed, b, prev, "Warning",
                    "Roblox may have changed its single-instance mechanism: starting a game on build " + b + " closed an existing game (PID "
                    + obs.LostExistingPid.ToString(CultureInfo.InvariantCulture) + "). Cookie Jar stopped the profile to protect the other games. "
                    + "Named objects seen in the new client: " + FormatNamedObjects(obs.NamedObjectsSeen) + ".");
            }

            // 4. No singleton handle was closed while other games ran.
            if (obs.Outcome == LaunchOutcome.Ok && !obs.SingletonClosed && obs.OtherClientsRunning >= 1)
            {
                return NotifyOnce(RobloxHealthKind.MechanismChanged, NotifiedMechanismChanged, b, prev, "Warning",
                    "Roblox may have changed its single-instance mechanism: build " + b + " started without the ROBLOX_singletonMutex / ROBLOX_singletonEvent handles Cookie Jar closes. "
                    + "Further games may replace older ones. Named objects seen in the new client: " + FormatNamedObjects(obs.NamedObjectsSeen) + ".");
            }

            // 5. Proven multi-instance on this build.
            if (obs.Outcome == LaunchOutcome.Ok && obs.SingletonClosed && obs.OtherClientsRunning >= 1 && b != UnknownBuild)
            {
                RecordKnownGood(b, known);
                return null;
            }

            // 6. A build that was never proven to run several games together.
            if (known.Count > 0 && b != UnknownBuild && !known.Contains(b) && !string.Equals(GetValue(NotifiedRobloxUpdated), b, StringComparison.Ordinal))
            {
                SetValue(NotifiedRobloxUpdated, b);
                return Make(RobloxHealthKind.RobloxUpdated, "Info",
                    "Roblox has updated since Cookie Jar last ran several games together (was " + prev + ", now " + b + "). "
                    + "Cookie Jar checks each launch and will warn here if multi-instance stops working.",
                    b, prev);
            }

            return null;
        }

        private RobloxHealthNotice NotifyOnce(RobloxHealthKind kind, string key, string b, string prev, string level, string text)
        {
            if (string.Equals(GetValue(key), b, StringComparison.Ordinal)) return null;
            SetValue(key, b);
            return Make(kind, level, text, b, prev);
        }

        private static RobloxHealthNotice Make(RobloxHealthKind kind, string level, string text, string b, string prev)
        {
            return new RobloxHealthNotice
            {
                Kind = kind,
                Level = level,
                Text = text,
                BuildKey = b,
                PreviousBuildKey = prev,
                SuggestAppUpdateCheck = kind != RobloxHealthKind.PlayerMissing
            };
        }

        private void RecordKnownGood(string b, List<string> known)
        {
            List<string> list = new List<string>(known);
            list.RemoveAll(delegate(string s) { return string.Equals(s, b, StringComparison.Ordinal); });
            list.Insert(0, b);
            while (list.Count > MaxKnownGood)
            {
                list.RemoveAt(list.Count - 1);
            }
            Values()[KnownGoodKey] = string.Join("|", list.ToArray());
            Save();
        }

        private List<string> ParseKnownGood()
        {
            List<string> list = new List<string>();
            string raw = GetValue(KnownGoodKey);
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string part in raw.Split('|'))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) list.Add(trimmed);
            }
            return list;
        }

        private static bool TryReadTicks(string raw, out DateTime utc)
        {
            utc = DateTime.MinValue;
            long ticks;
            if (string.IsNullOrEmpty(raw)) return false;
            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) return false;
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return false;
            utc = new DateTime(ticks, DateTimeKind.Utc);
            return true;
        }

        private Dictionary<string, string> Values()
        {
            if (_values == null)
            {
                Dictionary<string, string> loaded = null;
                try
                {
                    loaded = _store.Load();
                }
                catch (Exception)
                {
                    loaded = null;
                }
                _values = loaded ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
            return _values;
        }

        private string GetValue(string key)
        {
            string value;
            return Values().TryGetValue(key, out value) ? value : null;
        }

        private void SetValue(string key, string value)
        {
            Values()[key] = value;
            Save();
        }

        private void Save()
        {
            try
            {
                _store.Save(Values());
            }
            catch (Exception)
            {
                // Persistence is best effort.
            }
        }
    }
}
