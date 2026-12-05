// AutoPlay.cs
//
// Clicks the Adopt Me "Play" button on the title card once per client, after the client window
// is ready. The state machine only: capture, click and window checks come from IAutoPlayHost, so
// it is testable with fakes. C# 5, .NET Framework 4. No UI thread work.
//
// Session states: Watching -> Clicked (click not confirmed, retry) -> Done
//                 | Dismissed (user pressed Play) | TimedOut | GaveUp | WindowGone | Cancelled.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;

namespace RbxMulti
{
    internal enum AutoPlayState { Watching, Clicked, Done, Dismissed, GaveUp, TimedOut, WindowGone, Cancelled }

    internal sealed class AutoPlayClickResult
    {
        public bool Delivered;
        public bool Confirmed;
        public bool UserActive;
        public string Method;   // e.g. "PostMessage", null when not delivered
        public string Error;    // null when fine
    }

    internal interface IAutoPlayHost
    {
        bool WindowAlive();                             // false = process or window gone
        Bitmap Capture();                               // null = could not capture. Session disposes it.
        AutoPlayClickResult Click(PlayButtonMatch m);   // one verified attempt
    }

    internal interface IAutoPlayClock
    {
        long NowMs { get; }
        bool Sleep(int ms, CancellationToken ct);       // false when cancelled
    }

    internal sealed class SystemAutoPlayClock : IAutoPlayClock
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();

        public long NowMs { get { return _sw.ElapsedMilliseconds; } }

        public bool Sleep(int ms, CancellationToken ct)
        {
            return !ct.WaitHandle.WaitOne(ms);
        }
    }

    internal static class AutoPlayVerify
    {
        // Re-captures every stepMs up to timeoutMs. True as soon as the Play button is gone.
        // Null frames (and capture exceptions) mean keep waiting. Frames are disposed here.
        public static bool WaitGone(Func<Bitmap> capture, IAutoPlayClock clock, int timeoutMs, int stepMs, CancellationToken ct)
        {
            long start = clock.NowMs;
            while (true)
            {
                if (ct.IsCancellationRequested) return false;

                Bitmap frame = null;
                if (capture != null)
                {
                    try { frame = capture(); }
                    catch (Exception) { frame = null; }
                }
                if (frame != null)
                {
                    bool gone;
                    try { gone = PlayButtonDetector.IsGone(frame); }
                    finally { frame.Dispose(); }
                    if (gone) return true;
                }

                if (clock.NowMs - start >= timeoutMs) return false;
                if (!clock.Sleep(stepMs, ct)) return false;
            }
        }
    }

    internal sealed class AutoPlaySession
    {
        public static class Timing
        {
            public static int PollMs = 1500;
            public static int TimeoutMs = 120000;
            public static int MaxAttempts = 3;
            public static int StableFrames = 2;
            public static int GoneFrames = 2;
            public static int VerifyTimeoutMs = 2500;
            public static int VerifyStepMs = 300;
        }

        private readonly int _pid;
        private readonly IAutoPlayHost _host;
        private readonly IAutoPlayClock _clock;
        private readonly Action<string> _log;
        private readonly long _startMs;

        private AutoPlayState _state = AutoPlayState.Watching;
        private int _attempts;
        private int _stable;
        private int _gone;
        private bool _sawButton;
        private bool _userActiveLogged;
        private PlayButtonMatch _last;

        public AutoPlaySession(int pid, IAutoPlayHost host, IAutoPlayClock clock, Action<string> log)
        {
            if (host == null) throw new ArgumentNullException("host");
            if (clock == null) throw new ArgumentNullException("clock");
            _pid = pid;
            _host = host;
            _clock = clock;
            _log = log;
            _startMs = clock.NowMs;
        }

        public int Pid { get { return _pid; } }
        public AutoPlayState State { get { return _state; } }
        public int Attempts { get { return _attempts; } }

        public bool IsFinished
        {
            get { return _state != AutoPlayState.Watching && _state != AutoPlayState.Clicked; }
        }

        internal static string Line(int pid, string text)
        {
            return "[AutoPlay] PID " + pid.ToString(CultureInfo.InvariantCulture) + ": " + text;
        }

        // One poll. Returns IsFinished.
        public bool Step()
        {
            if (IsFinished) return true;

            long elapsed = _clock.NowMs - _startMs;
            if (elapsed >= Timing.TimeoutMs)
            {
                if (_state == AutoPlayState.Clicked || _attempts > 0)
                {
                    _state = AutoPlayState.GaveUp;
                    if (_attempts >= Timing.MaxAttempts)
                    {
                        Log("Play button still showing after " + N(Timing.MaxAttempts) + " attempts; stopped. Press Play yourself.");
                    }
                    else
                    {
                        Log("Play button still showing after " + N(_attempts) + " attempt(s) when time ran out; stopped. Press Play yourself.");
                    }
                }
                else
                {
                    _state = AutoPlayState.TimedOut;
                    Log("no Adopt Me title screen seen within " + N(Timing.TimeoutMs / 1000) + " s; nothing clicked.");
                }
                return true;
            }

            if (!WindowAlive())
            {
                _state = AutoPlayState.WindowGone;
                Log("window closed; stopped.");
                return true;
            }

            Bitmap frame = CaptureSafe();
            if (frame == null) return false;

            int fw;
            int fh;
            PlayButtonMatch m;
            try
            {
                fw = frame.Width;
                fh = frame.Height;
                m = PlayButtonDetector.Find(frame);
            }
            finally
            {
                frame.Dispose();
            }

            if (_state == AutoPlayState.Clicked)
            {
                if (m == null)
                {
                    _gone++;
                    if (_gone >= Timing.GoneFrames)
                    {
                        _state = AutoPlayState.Done;
                        Log("Play pressed, title screen gone after " + N(_attempts) + " attempt(s).");
                        return true;
                    }
                    return false;
                }
                if (_attempts >= Timing.MaxAttempts)
                {
                    _state = AutoPlayState.GaveUp;
                    Log("Play button still showing after " + N(Timing.MaxAttempts) + " attempts; stopped. Press Play yourself.");
                    return true;
                }
            }

            if (m == null)
            {
                _stable = 0;
                if (_sawButton && _attempts == 0)
                {
                    _gone++;
                    if (_gone >= Timing.GoneFrames)
                    {
                        _state = AutoPlayState.Dismissed;
                        Log("title screen closed without Cookie Jar clicking; stopped.");
                        return true;
                    }
                }
                return false;
            }

            // The button is on screen. Require the same spot on consecutive polls before clicking.
            _gone = 0;
            _sawButton = true;
            double tol = Math.Max(6.0, 0.15 * m.Bounds.Height);
            if (_last != null && Dist(_last.Centre, m.Centre) <= tol) _stable++;
            else _stable = 1;
            _last = m;
            if (_stable < Timing.StableFrames) return false;

            // Safety: never click outside the match or outside the frame.
            if (!m.Bounds.Contains(m.Centre) || !new Rectangle(0, 0, fw, fh).Contains(m.Centre))
            {
                _stable = 0;
                return false;
            }

            AutoPlayClickResult r;
            try
            {
                r = _host.Click(m);
            }
            catch (Exception ex)
            {
                r = new AutoPlayClickResult { Error = ex.Message };
            }
            if (r == null) r = new AutoPlayClickResult { Error = "no result" };

            if (r.UserActive)
            {
                if (!_userActiveLogged)
                {
                    _userActiveLogged = true;
                    Log("you are using the mouse or keyboard; waiting to press Play.");
                }
                _stable = 0;
                return false;
            }

            _attempts++;
            Log("Play button at (" + N(m.Centre.X) + "," + N(m.Centre.Y) + ") " + N(m.Bounds.Width) + "x" + N(m.Bounds.Height)
                + ", confidence " + m.Confidence.ToString("0.00", CultureInfo.InvariantCulture)
                + "; click attempt " + N(_attempts) + "/" + N(Timing.MaxAttempts) + ".");

            if (r.Confirmed)
            {
                _state = AutoPlayState.Done;
                Log("Play pressed, title screen gone (" + (r.Method ?? "unknown") + ").");
                return true;
            }

            _state = AutoPlayState.Clicked;
            _stable = 0;
            Log("attempt " + N(_attempts) + "/" + N(Timing.MaxAttempts) + " did not register: " + (r.Error ?? "no change"));
            return false;
        }

        // Polls until finished, cancelled, or the session times out.
        public AutoPlayState Run(CancellationToken ct)
        {
            Log("watching for the Adopt Me Play button (up to " + N(Timing.TimeoutMs / 1000) + " s).");
            while (!IsFinished)
            {
                if (ct.IsCancellationRequested)
                {
                    MarkCancelled();
                    break;
                }
                Step();
                if (IsFinished) break;
                if (!_clock.Sleep(Timing.PollMs, ct))
                {
                    MarkCancelled();
                    break;
                }
            }
            return _state;
        }

        private void MarkCancelled()
        {
            if (IsFinished) return;
            _state = AutoPlayState.Cancelled;
            Log("cancelled.");
        }

        private bool WindowAlive()
        {
            try { return _host.WindowAlive(); }
            catch (Exception) { return false; }
        }

        private Bitmap CaptureSafe()
        {
            try { return _host.Capture(); }
            catch (Exception) { return null; }
        }

        private void Log(string text)
        {
            if (_log == null) return;
            try { _log(Line(_pid, text)); }
            catch (Exception) { }
        }

        private static string N(int v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private static double Dist(Point a, Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    internal sealed class AutoPlayManager : IDisposable
    {
        private sealed class Entry
        {
            public AutoPlaySession Session;
            public CancellationTokenSource Cts;
            public Thread Thread;
        }

        private readonly IAutoPlayClock _clock;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private readonly Dictionary<int, Entry> _running = new Dictionary<int, Entry>();
        private readonly HashSet<int> _started = new HashSet<int>();
        private bool _enabled = true;
        private bool _disposed;

        // Tests: Start runs the session on the caller's thread.
        internal bool RunInline;

        public AutoPlayManager(IAutoPlayClock clock, Action<string> log)
        {
            if (clock == null) throw new ArgumentNullException("clock");
            _clock = clock;
            _log = log;
        }

        public bool Enabled
        {
            get { lock (_lock) { return _enabled; } }
            set
            {
                lock (_lock) { _enabled = value; }
                if (!value) CancelAll();
            }
        }

        // One shot per PID for the life of the manager, even after the session finished.
        public bool Start(int pid, IAutoPlayHost host)
        {
            if (pid <= 0 || host == null) return false;

            Entry entry;
            lock (_lock)
            {
                if (_disposed || !_enabled) return false;
                if (_started.Contains(pid)) return false;
                _started.Add(pid);
                entry = new Entry();
                entry.Session = new AutoPlaySession(pid, host, _clock, LogSafe);
                entry.Cts = new CancellationTokenSource();
                _running[pid] = entry;
            }

            if (RunInline)
            {
                RunEntry(pid, entry);
                return true;
            }

            Thread t = new Thread(delegate() { RunEntry(pid, entry); });
            t.IsBackground = true;
            t.Name = "AutoPlay PID " + pid.ToString(CultureInfo.InvariantCulture);
            t.Priority = ThreadPriority.BelowNormal;
            lock (_lock) { entry.Thread = t; }
            t.Start();
            return true;
        }

        public void Cancel(int pid)
        {
            Entry e;
            lock (_lock)
            {
                if (!_running.TryGetValue(pid, out e)) return;
            }
            CancelEntry(e);
        }

        public void CancelAll()
        {
            List<Entry> list = new List<Entry>();
            lock (_lock) { list.AddRange(_running.Values); }
            foreach (Entry e in list) CancelEntry(e);
        }

        public bool WasStarted(int pid)
        {
            lock (_lock) { return _started.Contains(pid); }
        }

        public int RunningCount
        {
            get { lock (_lock) { return _running.Count; } }
        }

        // Cancels everything and waits at most 200 ms in total. Nothing is logged afterwards.
        public void Dispose()
        {
            List<Thread> threads = new List<Thread>();
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (Entry e in _running.Values)
                {
                    if (e.Thread != null) threads.Add(e.Thread);
                }
            }

            CancelAll();

            Stopwatch sw = Stopwatch.StartNew();
            foreach (Thread t in threads)
            {
                int left = 200 - (int)sw.ElapsedMilliseconds;
                if (left <= 0) break;
                if (t != Thread.CurrentThread) t.Join(left);
            }
        }

        private void RunEntry(int pid, Entry e)
        {
            try
            {
                e.Session.Run(e.Cts.Token);
            }
            catch (Exception ex)
            {
                LogSafe(AutoPlaySession.Line(pid, "stopped after an error: " + ex.Message));
            }
            finally
            {
                lock (_lock) { _running.Remove(pid); }
            }
        }

        private static void CancelEntry(Entry e)
        {
            try { e.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private void LogSafe(string line)
        {
            lock (_lock)
            {
                if (_disposed) return;
            }
            if (_log == null) return;
            try { _log(line); }
            catch (Exception) { }
        }
    }
}
