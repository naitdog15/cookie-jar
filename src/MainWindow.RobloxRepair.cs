using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace RbxMulti
{
    public partial class MainWindow
    {
        private InfoBanner _robloxNotice;
        private Button _robloxRepairButton;
        private StackPanel _robloxNoticePanel;
        private List<StaleRobloxCopy> _removableCopies = new List<StaleRobloxCopy>();
        private RobloxCopyAudit _lastAudit;
        private bool _robloxAuditBusy, _robloxRepairBusy;
        private bool _robloxAuditPending;
        private bool _robloxAuditFailLogged;
        private DateTime _lastRobloxAuditUtc = DateTime.MinValue;
        private string _lastRobloxAuditText;
        private RobloxHealthMonitor _robloxHealth;
        private StackPanel _healthPanel;
        private InfoBanner _healthBanner;
        private Button _updateCookieJarButton;
        private Button _dismissHealthButton;
        private string _healthText;

        private UIElement BuildRobloxNotice()
        {
            StackPanel outer = new StackPanel();
            _robloxNoticePanel = new StackPanel();
            _robloxNoticePanel.Visibility = Visibility.Collapsed;
            _robloxNoticePanel.Margin = new Thickness(0, 8, 0, 0);
            _robloxNotice = new InfoBanner();
            _robloxNoticePanel.Children.Add(_robloxNotice);
            _robloxRepairButton = PillButton.Create("Remove old Roblox copies", PillStyle.Secondary);
            _robloxRepairButton.HorizontalAlignment = HorizontalAlignment.Right;
            _robloxRepairButton.Margin = new Thickness(0, 8, 0, 0);
            _robloxRepairButton.Visibility = Visibility.Collapsed;
            _robloxRepairButton.Click += OnRemoveOutdatedRobloxClick;
            _robloxNoticePanel.Children.Add(_robloxRepairButton);
            outer.Children.Add(_robloxNoticePanel);

            _healthPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
            _healthBanner = new InfoBanner();
            _healthPanel.Children.Add(_healthBanner);
            StackPanel healthButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            _updateCookieJarButton = PillButton.Create("Update Cookie Jar", PillStyle.Primary);
            _updateCookieJarButton.Visibility = Visibility.Collapsed;
            _updateCookieJarButton.Click += OnUpdateCookieJarFromNotice;
            _dismissHealthButton = PillButton.Create("Dismiss", PillStyle.Secondary);
            _dismissHealthButton.Margin = new Thickness(8, 0, 0, 0);
            _dismissHealthButton.Click += delegate { _healthPanel.Visibility = Visibility.Collapsed; };
            healthButtons.Children.Add(_updateCookieJarButton);
            healthButtons.Children.Add(_dismissHealthButton);
            _healthPanel.Children.Add(healthButtons);
            outer.Children.Add(_healthPanel);

            Activated += delegate
            {
                if ((DateTime.UtcNow - _lastRobloxAuditUtc).TotalSeconds >= 30) RefreshRobloxNotice("window activated");
            };

            try { _robloxHealth = new RobloxHealthMonitor(new FileRobloxHealthStore(RobloxHealthMonitor.DefaultStorePath())); }
            catch (Exception) { _robloxHealth = null; }
            if (_manager != null) _manager.Observed += OnLaunchObserved;
            return outer;
        }

        private void OnLaunchObserved(LaunchObservation obs)
        {
            if (_exiting || _robloxHealth == null || obs == null) return;
            RobloxHealthNotice notice = null;
            try { notice = _robloxHealth.Evaluate(obs); } catch (Exception) { notice = null; }
            if (notice == null) return;
            ShowHealthNotice(notice);
            QueueRobloxChangeReport(notice, obs);
        }

        private void QueueRobloxChangeReport(RobloxHealthNotice notice, LaunchObservation obs)
        {
            if (_exiting || notice == null || obs == null) return;

            RobloxChangeInputs inputs = new RobloxChangeInputs();
            inputs.Kind = notice.Kind;
            inputs.NoticeLevel = notice.Level;
            inputs.NoticeText = notice.Text;
            inputs.BuildKey = notice.BuildKey;
            inputs.PreviousBuildKey = notice.PreviousBuildKey;
            inputs.Outcome = obs.Outcome;
            inputs.SingletonClosed = obs.SingletonClosed;
            inputs.ClosedCount = obs.ClosedCount;
            inputs.OtherClientsRunning = obs.OtherClientsRunning;
            inputs.InstallerHandOff = obs.InstallerHandOff;
            inputs.LostExistingClient = obs.LostExistingPid != 0;
            inputs.NamedObjectsSeen = obs.NamedObjectsSeen == null ? new List<string>() : new List<string>(obs.NamedObjectsSeen);
            try
            {
                inputs.PlayerExeFolderName = string.IsNullOrEmpty(obs.PlayerExe) ? null : Path.GetFileName(Path.GetDirectoryName(obs.PlayerExe));
            }
            catch (Exception) { inputs.PlayerExeFolderName = null; }
            inputs.AppVersion = AppVersion.Display;
            inputs.NowLocal = DateTime.Now;

            string noticeText = notice.Text;
            string level = notice.Level;
            ThreadPool.QueueUserWorkItem(delegate
            {
                RobloxChangeWriteResult result = null;
                try
                {
                    inputs.SensitiveNames = GatherReportSensitiveNames();
                    inputs.Installer = RobloxChangeReport.ReadNewestInstallerLog(RobloxChangeReport.DefaultRobloxLogsFolder(), DateTime.UtcNow.AddHours(-2));
                    try { inputs.LauncherLogText = LauncherLog.ReadRecent(); }
                    catch (Exception) { inputs.LauncherLogText = null; }
                    result = RobloxChangeReport.TryWrite(inputs, RobloxChangeReport.DefaultStartDir(), RobloxChangeReport.DefaultStoredRepoPath(), new FileRobloxHealthStore(RobloxChangeReport.DefaultDedupePath()));
                }
                catch (Exception ex)
                {
                    result = new RobloxChangeWriteResult { Error = ex.GetType().Name };
                }
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_exiting || result == null) return;
                        if (result.Written)
                        {
                            AppendLog("Local diagnostics report saved: " + result.RelativePath + " (this PC only; not uploaded or committed)");
                            if (!string.IsNullOrEmpty(_healthText) && _healthText.StartsWith(noticeText, StringComparison.Ordinal) && _healthPanel.Visibility == Visibility.Visible)
                                AppendHealthNote(level, "A local diagnostics report was saved to " + result.RelativePath + ".");
                        }
                        else if (!string.IsNullOrEmpty(result.Error))
                        {
                            AppendLog("Local diagnostics report not saved: " + result.Error);
                        }
                    }));
                }
                catch (Exception) { }
            });
        }

        private static List<string> GatherReportSensitiveNames()
        {
            List<string> list = new List<string>();
            try
            {
                foreach (Account a in AccountStore.GetAccounts())
                {
                    if (!string.IsNullOrEmpty(a.Username)) list.Add(a.Username);
                    if (!string.IsNullOrEmpty(a.Label)) list.Add(a.Label);
                    if (a.UserId > 0) list.Add(a.UserId.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (Exception) { }
            try
            {
                if (!string.IsNullOrEmpty(Environment.UserName)) list.Add(Environment.UserName);
                if (!string.IsNullOrEmpty(Environment.MachineName)) list.Add(Environment.MachineName);
            }
            catch (Exception) { }
            return list;
        }

        private void ShowHealthNotice(RobloxHealthNotice notice)
        {
            _healthText = notice.Text;
            _healthBanner.Show(notice.Level, _healthText);
            _healthPanel.Visibility = Visibility.Visible;
            _updateCookieJarButton.Visibility = Visibility.Collapsed;
            AppendLog("Roblox check: " + notice.Text);
            if (notice.SuggestAppUpdateCheck) MaybeCheckForCookieJarFix(notice.BuildKey, notice.Level);
        }

        private void AppendHealthNote(string level, string extra)
        {
            if (string.IsNullOrEmpty(_healthText)) return;
            _healthText = _healthText + " " + extra;
            _healthBanner.Show(level, _healthText);
            _healthPanel.Visibility = Visibility.Visible;
        }

        private void OnUpdateCookieJarFromNotice(object sender, RoutedEventArgs e) { OnCheckUpdates(sender, e); }

        /// <summary>Non-blocking: audits on the thread pool, then updates the notice on the UI thread. Requests made while busy are queued.</summary>
        private void RefreshRobloxNotice(string reason)
        {
            if (_robloxAuditBusy || _robloxRepairBusy)
            {
                _robloxAuditPending = true;
                return;
            }
            _lastRobloxAuditUtc = DateTime.UtcNow;
            _robloxAuditBusy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                RobloxCopyAudit audit = null;
                string failure = null;
                try { audit = RobloxRepair.Audit(new RobloxRepairEnvironment(), RobloxLocator.GetCandidatesFresh()); }
                catch (Exception ex) { failure = ex.Message; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _robloxAuditBusy = false;
                        if (_exiting) return;
                        if (failure != null)
                        {
                            if (!_robloxAuditFailLogged)
                            {
                                _robloxAuditFailLogged = true;
                                AppendLog("Roblox install check failed: " + failure);
                            }
                        }
                        else
                        {
                            ApplyRobloxAudit(audit, reason);
                        }
                        if (_robloxAuditPending && !_robloxRepairBusy)
                        {
                            _robloxAuditPending = false;
                            RefreshRobloxNotice("queued");
                        }
                    }));
                }
                catch (Exception) { }
            });
        }

        private void ApplyRobloxAudit(RobloxCopyAudit audit, string reason)
        {
            if (audit == null) return;

            List<string> parts = new List<string>();
            parts.AddRange(audit.Warnings);
            parts.AddRange(audit.Notes);
            foreach (StaleRobloxCopy r in audit.Removable) parts.Add(r.Folder ?? "keys");
            string key = string.Join("|", parts.ToArray());

            _lastAudit = audit;
            _removableCopies = audit.Removable;

            if (audit.Warnings.Count == 0 && audit.Removable.Count == 0)
            {
                _robloxNoticePanel.Visibility = Visibility.Collapsed;
                _robloxRepairButton.Visibility = Visibility.Collapsed;
                _removableCopies = new List<StaleRobloxCopy>();
                if (_lastRobloxAuditText != null) AppendLog("Roblox installs: nothing to fix");
                _lastRobloxAuditText = null;
                return;
            }

            if (audit.Warnings.Count > 0)
            {
                _robloxNotice.Show("Warning", string.Join(" ", audit.Warnings.ToArray()));
            }
            else
            {
                string info = "Old Roblox copies can be removed.";
                foreach (string n in audit.Notes)
                {
                    if (n.StartsWith("Cookie Jar found", StringComparison.Ordinal)) { info = n; break; }
                }
                _robloxNotice.Show("Info", info);
            }
            _robloxNoticePanel.Visibility = Visibility.Visible;
            _robloxRepairButton.Visibility = audit.Removable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (key != _lastRobloxAuditText)
            {
                foreach (string w in audit.Warnings) AppendLog("(" + reason + ") " + w);
                foreach (string n in audit.Notes) AppendLog("(" + reason + ") " + n);
                _lastRobloxAuditText = key;
            }
        }

        private static string DescribeCopy(StaleRobloxCopy c)
        {
            string version = c.PlayerExe == null ? "empty folder, no Roblox player" : (c.StaleVersion == null ? "unknown" : c.StaleVersion.ToString());
            return version + ", " + SizeText(c.SizeBytes);
        }

        private static string SizeText(long bytes)
        {
            if (bytes < 0) return "size unknown";
            return ((long)Math.Round(bytes / 1048576.0)).ToString(CultureInfo.InvariantCulture) + " MB";
        }

        private static void AppendCapped(StringBuilder sb, List<string> lines)
        {
            for (int i = 0; i < lines.Count && i < 15; i++) sb.AppendLine(lines[i]);
            if (lines.Count > 15) sb.AppendLine("  ...and " + (lines.Count - 15).ToString(CultureInfo.InvariantCulture) + " more");
        }

        private static string BuildRemovalText(List<StaleRobloxCopy> list, string keptExe, List<string> keptRegistered)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Cookie Jar will permanently delete these old Roblox copies. Roblox and Cookie Jar do not use them.");
            sb.AppendLine();

            List<string> perUser = new List<string>();
            List<string> programFiles = new List<string>();
            foreach (StaleRobloxCopy c in list)
            {
                if (c.Folder == null) continue;
                if (c.Location == "per-user") perUser.Add("  " + Path.GetFileName(c.Folder) + "  (" + DescribeCopy(c) + ")");
                else programFiles.Add("  " + c.Folder + "  (" + DescribeCopy(c) + ")");
            }
            if (perUser.Count > 0)
            {
                sb.AppendLine("Per-user copies (%LOCALAPPDATA%\\Roblox\\Versions):");
                AppendCapped(sb, perUser);
            }
            if (programFiles.Count > 0)
            {
                sb.AppendLine("Program Files copies (shared by every Windows user on this PC; Cookie Jar runs as administrator, so it can delete them):");
                AppendCapped(sb, programFiles);
            }
            sb.AppendLine();

            List<string> keys = new List<string>();
            foreach (StaleRobloxCopy c in list)
                foreach (string k in c.HkcuKeys)
                {
                    bool seen = false;
                    foreach (string e in keys) if (string.Equals(e, k, StringComparison.OrdinalIgnoreCase)) seen = true;
                    if (!seen) keys.Add(k);
                }
            sb.AppendLine("Registry changes (HKEY_CURRENT_USER only):");
            if (keys.Count == 0)
            {
                sb.AppendLine("  None. No registry keys are changed.");
            }
            else
            {
                List<string> keyLines = new List<string>();
                foreach (string k in keys) keyLines.Add("  Remove HKEY_CURRENT_USER\\" + k);
                AppendCapped(sb, keyLines);
                sb.AppendLine("  A .reg backup of each key is saved first to %LOCALAPPDATA%\\RobloxMultiLauncher\\backups.");
            }
            sb.AppendLine();

            sb.AppendLine("Kept: the copy Cookie Jar launches (" + keptExe + ")"
                + (keptRegistered.Count > 0 ? " and the copy Roblox registers for this PC (" + string.Join("; ", keptRegistered.ToArray()) + ")" : "") + ".");
            sb.AppendLine();
            sb.AppendLine("HKEY_LOCAL_MACHINE, Roblox Studio, your accounts, logs and settings are never changed. Deleted folders cannot be restored; Roblox downloads whatever it needs on its next update.");
            sb.AppendLine();
            sb.Append("Close every Roblox game and wait for any Roblox installer to finish first. Continue?");
            return sb.ToString();
        }

        private void OnRemoveOutdatedRobloxClick(object sender, RoutedEventArgs e)
        {
            List<StaleRobloxCopy> list = _removableCopies;
            if (list == null || list.Count == 0 || _robloxRepairBusy) return;

            string keptExe = _lastAudit == null || _lastAudit.KeptExe == null ? "unknown" : _lastAudit.KeptExe;
            List<string> keptRegistered = _lastAudit == null ? new List<string>() : _lastAudit.KeptRegisteredFolders;
            string text = BuildRemovalText(list, keptExe, keptRegistered);

            if (MessageBox.Show(this, text, "Remove old Roblox copies", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                AppendLog("Old Roblox copies kept (removal declined)");
                return;
            }

            List<StaleRobloxCopy> snapshot = new List<StaleRobloxCopy>(list);
            _robloxRepairBusy = true;
            _robloxRepairButton.IsEnabled = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string report = null, backup = null;
                RepairOutcome outcome = RepairOutcome.Failed;
                try { outcome = RobloxRepair.Execute(new RobloxRepairEnvironment(), snapshot, RobloxLocator.GetCandidatesFresh(), out report, out backup); }
                catch (Exception ex) { report = ex.Message; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _robloxRepairBusy = false;
                        _robloxRepairButton.IsEnabled = true;
                        AppendLog("Remove old Roblox copies: " + outcome + ". " + (report ?? "").Replace(Environment.NewLine, " | "));
                        MessageBox.Show(this, "Remove old Roblox copies: " + outcome + "." + Environment.NewLine + Environment.NewLine + (report ?? ""),
                            "Remove old Roblox copies", MessageBoxButton.OK,
                            outcome == RepairOutcome.Removed ? MessageBoxImage.Information : MessageBoxImage.Warning);
                        _lastRobloxAuditText = null;
                        RobloxLocator.InvalidateCache();
                        RefreshRobloxNotice("after removal");
                    }));
                }
                catch (Exception) { }
            });
        }
    }
}
