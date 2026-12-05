// MainWindow.AutoPlay.cs
//
// Auto-press Play on the Adopt Me title screen (partial class MainWindow, C# 5).
//   * Setting key: 'autoplay' in minibar.settings (autoplay=true|false, default true). Toggle in the Settings expander.
//   * Covers profile/account launches only (InstanceManager.Observed with LaunchOutcome.Ok). Games started by hand
//     and the website launch path are never touched.
//   * Engine: AutoPlayManager / AutoPlaySession (AutoPlay.cs) with PlayButtonDetector (PlayButtonDetector.cs).
//     This file supplies the window host (RobloxAutoPlayHost, background thread only) and the lifecycle wiring.
//   * Nothing here ends, closes or signals a process.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace RbxMulti
{
    // Adapter between AutoPlaySession and the real Roblox window. Every method runs on the session's background
    // thread: InputSim.ClickClient takes AntiIdleClicker.ClickLock and sleeps, so it must never run on the UI thread.
    internal sealed class RobloxAutoPlayHost : IAutoPlayHost
    {
        private const int UserActiveMs = 1500;

        private readonly int _pid;
        private readonly CancellationToken _ct;
        private readonly IAutoPlayClock _clock;
        private IntPtr _hwnd = IntPtr.Zero;

        public RobloxAutoPlayHost(int pid, CancellationToken ct, IAutoPlayClock clock)
        {
            _pid = pid;
            _ct = ct;
            _clock = clock;
        }

        // Re-resolves the window whenever the cached handle is missing or dead.
        private IntPtr ResolveWindow()
        {
            if (_hwnd == IntPtr.Zero || !WindowManager.IsWindowAlive(_hwnd))
            {
                _hwnd = WindowManager.FindWindowForPid(_pid, 0);
            }
            return _hwnd;
        }

        public bool WindowAlive()
        {
            try
            {
                using (Process p = Process.GetProcessById(_pid))
                {
                    if (p.HasExited) { return false; }
                }
            }
            catch (ArgumentException) { return false; }
            catch (Exception) { /* access issue: assume alive */ }

            // Window not resolved yet (process alive) counts as alive; otherwise the window must still exist.
            IntPtr h = ResolveWindow();
            return h == IntPtr.Zero || WindowManager.IsWindowAlive(h);
        }

        public System.Drawing.Bitmap Capture()
        {
            try
            {
                IntPtr h = ResolveWindow();
                if (h == IntPtr.Zero) { return null; }
                string method;
                return CashOutDetector.CaptureWindow(h, out method);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public AutoPlayClickResult Click(PlayButtonMatch m)
        {
            AutoPlayClickResult res = new AutoPlayClickResult();
            try
            {
                if (_ct.IsCancellationRequested) { res.Error = "cancelled"; return res; }
                IntPtr h = ResolveWindow();
                if (h == IntPtr.Zero || m == null)
                {
                    res.Error = "window or button not resolved";
                    return res;
                }

                InputSim.NativeWin.RECT cr;
                if (!InputSim.NativeWin.GetClientRect(h, out cr))
                {
                    res.Error = "client rect unavailable";
                    return res;
                }
                int w = cr.Right - cr.Left;
                int hgt = cr.Bottom - cr.Top;
                if (m.Centre.X < 0 || m.Centre.X >= w || m.Centre.Y < 0 || m.Centre.Y >= hgt)
                {
                    res.Error = "button centre outside client area";
                    return res;
                }

                if (AntiIdleClicker.IdleMs() < UserActiveMs)
                {
                    res.UserActive = true;
                    return res;
                }

                ClickOptions opt = new ClickOptions();
                opt.Verify = delegate { return AutoPlayVerify.WaitGone(Capture, _clock, AutoPlaySession.Timing.VerifyTimeoutMs, AutoPlaySession.Timing.VerifyStepMs, _ct); };
                opt.AbortIf = delegate { return AntiIdleClicker.IdleMs() < UserActiveMs || _ct.IsCancellationRequested; };
                opt.RestoreFocus = true;
                opt.RestoreCursor = true;
                opt.Trace = new InputTrace();

                // PostMessage first, then the remaining techniques of the user's chosen order. ClickClient always runs
                // PrepareWindow (restore/foreground) first, so this has the same focus behaviour as CASH OUT and invite.
                List<ClickTech> order = new List<ClickTech>();
                order.Add(ClickTech.PostMessage);
                foreach (ClickTech t in InputSim.OrderFor(InputSim.Method))
                {
                    if (!order.Contains(t)) { order.Add(t); }
                }

                ClickReport rep = InputSim.ClickClient(h, m.Centre.X, m.Centre.Y, order.ToArray(), opt);

                res.Delivered = rep.Delivered;
                res.Confirmed = rep.Confirmed;
                res.UserActive = rep.ErrorCode == "user-active";
                res.Method = rep.Delivered ? InputSim.TechLabel(rep.TechUsed) : null;
                res.Error = rep.Error;

                if (rep.Delivered && !rep.Confirmed)
                {
                    try { InputDiagnostics.WriteFailureEvidence("autoplay", "Play click did not register", h, rep, m.Bounds); }
                    catch (Exception) { }
                }
                return res;
            }
            catch (Exception ex)
            {
                AutoPlayClickResult failed = new AutoPlayClickResult();
                failed.Error = ex.Message;
                return failed;
            }
        }
    }

    public partial class MainWindow
    {
        private bool _autoPlayOn = true;
        private CheckBox _autoPlayCheck;
        private AutoPlayManager _autoPlay;
        // One CancellationTokenSource per started PID, passed to the host. Guarded by _autoPlayLock.
        private readonly Dictionary<int, CancellationTokenSource> _autoPlayHostCts = new Dictionary<int, CancellationTokenSource>();
        private readonly object _autoPlayLock = new object();

        private void InitAutoPlay()
        {
            _autoPlay = new AutoPlayManager(new SystemAutoPlayClock(), AppendLogSafe);
            _autoPlay.Enabled = _autoPlayOn;
            _manager.Observed += OnAutoPlayObserved;
            _manager.Instances.CollectionChanged += OnAutoPlayInstancesChanged;
        }

        // UI thread. Must stay quick: it only creates the host and hands it to the manager.
        private void OnAutoPlayObserved(LaunchObservation obs)
        {
            if (_exiting || !_autoPlayOn || _autoPlay == null || obs == null) { return; }
            if (obs.Outcome != LaunchOutcome.Ok || obs.NewClientPid <= 0) { return; }

            int pid = obs.NewClientPid;
            try
            {
                lock (_autoPlayLock)
                {
                    CancellationTokenSource cts = new CancellationTokenSource();
                    RobloxAutoPlayHost host = new RobloxAutoPlayHost(pid, cts.Token, new SystemAutoPlayClock());
                    if (_autoPlay.Start(pid, host))
                    {
                        CancellationTokenSource old;
                        if (_autoPlayHostCts.TryGetValue(pid, out old) && old != null) { old.Dispose(); }
                        _autoPlayHostCts[pid] = cts;
                    }
                    else
                    {
                        cts.Dispose();
                    }
                }
            }
            catch (Exception) { }
        }

        private void OnAutoPlayInstancesChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            try
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    CancelAllAutoPlayHosts();
                    if (_autoPlay != null) { _autoPlay.CancelAll(); }
                    return;
                }
                if (e.OldItems == null || _autoPlay == null) { return; }
                foreach (object item in e.OldItems)
                {
                    RobloxInstance inst = item as RobloxInstance;
                    if (inst == null) { continue; }
                    _autoPlay.Cancel(inst.Pid);
                    CancelAutoPlayHost(inst.Pid);
                }
            }
            catch (Exception) { }
        }

        private void CancelAutoPlayHost(int pid)
        {
            lock (_autoPlayLock)
            {
                CancellationTokenSource cts;
                if (_autoPlayHostCts.TryGetValue(pid, out cts))
                {
                    _autoPlayHostCts.Remove(pid);
                    try { cts.Cancel(); } catch (Exception) { }
                    try { cts.Dispose(); } catch (Exception) { }
                }
            }
        }

        private void CancelAllAutoPlayHosts()
        {
            lock (_autoPlayLock)
            {
                foreach (KeyValuePair<int, CancellationTokenSource> pair in _autoPlayHostCts)
                {
                    try { pair.Value.Cancel(); } catch (Exception) { }
                    try { pair.Value.Dispose(); } catch (Exception) { }
                }
                _autoPlayHostCts.Clear();
            }
        }

        private UIElement BuildAutoPlaySetting()
        {
            _autoPlayCheck = MakeCheck("Auto-press Play on the Adopt Me title screen");
            _autoPlayCheck.IsChecked = _autoPlayOn;
            _autoPlayCheck.ToolTip = "On by default. When Cookie Jar launches an account, it watches that game window for up to 2 minutes "
                + "and clicks the green Play! button on the Adopt Me title card once (at most 3 tries), then stops. "
                + "Games you start yourself are never touched.";
            _autoPlayCheck.Checked += OnAutoPlayToggled;
            _autoPlayCheck.Unchecked += OnAutoPlayToggled;
            return _autoPlayCheck;
        }

        private void OnAutoPlayToggled(object sender, RoutedEventArgs e)
        {
            _autoPlayOn = _autoPlayCheck != null && _autoPlayCheck.IsChecked == true;
            if (_autoPlay != null) { _autoPlay.Enabled = _autoPlayOn; }
            if (!_autoPlayOn) { CancelAllAutoPlayHosts(); }
            AppendLog("Auto-press Play on the Adopt Me title screen: " + (_autoPlayOn ? "on" : "off") + ".");
            SaveMiniBarSettings();
        }

        private void DisposeAutoPlay()
        {
            try
            {
                if (_manager != null)
                {
                    _manager.Observed -= OnAutoPlayObserved;
                    _manager.Instances.CollectionChanged -= OnAutoPlayInstancesChanged;
                }
            }
            catch (Exception) { }

            try { CancelAllAutoPlayHosts(); } catch (Exception) { }

            try
            {
                if (_autoPlay != null) { _autoPlay.Dispose(); }
            }
            catch (Exception) { }
            _autoPlay = null;
        }

        private void ApplyAutoPlayTheme()
        {
            if (_autoPlayCheck != null) { _autoPlayCheck.Foreground = Theme.Text; }
        }
    }
}
