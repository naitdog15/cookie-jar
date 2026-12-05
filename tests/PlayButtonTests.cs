// PlayButtonTests.cs
//
// Tests for PlayButtonDetector and the AutoPlay state machine. Fixtures and fakes only:
// no capture of real windows, no input, no Roblox, no process access.
// Fixtures: <root>\tests\fixtures\*.png (new) and <root>\tests\*.png (real negatives).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;

namespace RbxMulti
{
    internal static class PlayButtonTests
    {
        private const string FixtureA = "adoptme_title_1720x700.png";
        private const string FixtureB = "adoptme_title_b_1720x700.png";

        private static readonly string[] RealNegatives =
        {
            "invite-whole-window_blue.png",
            "invite-whole-window_pink.png",
            "teleport_to_the_gifts_display_request_whole_window.png",
            "cashout_ref.png",
            "backpack_ui_window-whole_game_window.png",
            "third_person_view_gift.png"
        };

        private static readonly Color Grass = Color.FromArgb(87, 244, 74);
        private static readonly Color Face = Color.FromArgb(74, 198, 85);
        private static readonly Color Lip = Color.FromArgb(43, 165, 69);
        private static readonly Color Red = Color.FromArgb(220, 40, 40);
        private static readonly Color Backdrop = Color.FromArgb(90, 150, 90);

        private static string _testsDir;
        private static string _fixtureDir;
        private static Bitmap _a;   // fixture A, 32bppArgb, kept for the whole run
        private static Bitmap _b;   // fixture B

        internal static void Run(Action<string, bool> check)
        {
            string root = FindRoot();
            _testsDir = Path.Combine(root, "tests");
            _fixtureDir = Path.Combine(_testsDir, "fixtures");
            _a = Load(Path.Combine(_fixtureDir, FixtureA));
            _b = Load(Path.Combine(_fixtureDir, FixtureB));
            try
            {
                Fixtures(check);
                Scale(check);
                Padding(check);
                RealNegativeFrames(check);
                SyntheticNegatives(check);
                SyntheticPositive(check);
                IsGoneChecks(check);
                TimingCheck(check);
                StateMachine(check);
                ManagerChecks(check);
                WaitGoneChecks(check);
            }
            finally
            {
                _a.Dispose();
                _b.Dispose();
            }
        }

        // ----------------------------------------------------------------
        // Detector: fixtures
        // ----------------------------------------------------------------
        private static void Fixtures(Action<string, bool> check)
        {
            PlayButtonMatch ma = PlayButtonDetector.Find(_a);
            check("play fixture A found", ma != null);
            check("play fixture A confidence >= MinConfidence", ma.Confidence >= PlayButtonDetector.MinConfidence);
            check("play fixture A centre on the Play face", Near(ma.Centre, 829, 520, 12, 10));
            check("play fixture A bounds width 255..310", ma.Bounds.Width >= 255 && ma.Bounds.Width <= 310);
            check("play fixture A bounds height 42..62", ma.Bounds.Height >= 42 && ma.Bounds.Height <= 62);
            check("play fixture A centre inside bounds", ma.Bounds.Contains(ma.Centre));
            check("play fixture A never the Unlock button", InPlayRect(ma.Centre));

            PlayButtonMatch mb = PlayButtonDetector.Find(_b);
            check("play fixture B found", mb != null);
            check("play fixture B confidence >= MinConfidence", mb.Confidence >= PlayButtonDetector.MinConfidence);
            check("play fixture B centre on the Play face", Near(mb.Centre, 829, 516, 12, 10));
            check("play fixture B bounds width 255..310", mb.Bounds.Width >= 255 && mb.Bounds.Width <= 310);
            check("play fixture B bounds height 42..62", mb.Bounds.Height >= 42 && mb.Bounds.Height <= 62);
            check("play fixture B centre inside bounds", mb.Bounds.Contains(mb.Centre));
            check("play fixture B never the Unlock button", InPlayRect(mb.Centre));
        }

        // ----------------------------------------------------------------
        // Detector: scale invariance
        // ----------------------------------------------------------------
        private static void Scale(Action<string, bool> check)
        {
            double[] scales = { 0.5, 0.75, 1.5, 2.0 };
            foreach (double s in scales)
            {
                using (Bitmap r = Resize(_a, s))
                {
                    PlayButtonMatch m = PlayButtonDetector.Find(r);
                    string tag = "scale " + s.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "x";
                    check(tag + " found", m != null);
                    double ex = 829 * s;
                    double ey = 520 * s;
                    check(tag + " centre within 3% of W and H",
                        Math.Abs(m.Centre.X - ex) <= 0.03 * r.Width && Math.Abs(m.Centre.Y - ey) <= 0.03 * r.Height);
                }
            }
        }

        // ----------------------------------------------------------------
        // Detector: padding and a taller window
        // ----------------------------------------------------------------
        private static void Padding(Action<string, bool> check)
        {
            Color fill = Color.FromArgb(120, 120, 110);
            using (Bitmap canvas = Canvas(1720, 1400, fill))
            {
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    g.DrawImage(_a, 0, 350);
                }
                PlayButtonMatch m = PlayButtonDetector.Find(canvas);
                check("padded 1720x1400 found", m != null);
                check("padded 1720x1400 centre y ~870", m != null && Math.Abs(m.Centre.Y - 870) <= 12);
            }

            double s = 1358.0 / 700.0;
            int scaledW = (int)Math.Round(1720 * s);
            int cropX = (scaledW - 1716) / 2;
            using (Bitmap scaled = Resize(_a, scaledW, 1358))
            using (Bitmap canvas = Canvas(1716, 1358, fill))
            {
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    g.DrawImage(scaled, -cropX, 0);
                }
                PlayButtonMatch m = PlayButtonDetector.Find(canvas);
                check("tall 1716x1358 cropped found", m != null);
                check("tall 1716x1358 centre on the button",
                    m != null && Near(m.Centre, (int)Math.Round(829 * s) - cropX, (int)Math.Round(520 * s), 51, 41));
            }
        }

        // ----------------------------------------------------------------
        // Detector: real in-game negatives (must all be null, files must exist)
        // ----------------------------------------------------------------
        private static void RealNegativeFrames(Action<string, bool> check)
        {
            foreach (string name in RealNegatives)
            {
                string path = Path.Combine(_testsDir, name);
                check("negative file present: " + name, File.Exists(path));
                using (Bitmap bmp = Load(path))
                {
                    check("no Play button in " + name, PlayButtonDetector.Find(bmp) == null);
                }
            }
        }

        // ----------------------------------------------------------------
        // Detector: synthetic negatives
        // ----------------------------------------------------------------
        private static void SyntheticNegatives(Action<string, bool> check)
        {
            using (Bitmap img = Canvas(1720, 700, Color.Black))
                check("negative: solid black", PlayButtonDetector.Find(img) == null);

            using (Bitmap img = Canvas(1720, 700, Color.White))
                check("negative: solid white", PlayButtonDetector.Find(img) == null);

            using (Bitmap img = Canvas(1720, 700, Grass))
                check("negative: solid grass", PlayButtonDetector.Find(img) == null);

            using (Bitmap img = Canvas(1720, 700, Face))
                check("negative: solid face green", PlayButtonDetector.Find(img) == null);

            using (Bitmap img = Canvas(1720, 700, Grass))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    FillRounded(g, new Rectangle(688, 496, 283, 52), 14, Face);
                }
                check("negative: Play-size face bar on grass, no paper or text", PlayButtonDetector.Find(img) == null);
            }

            using (Bitmap img = Canvas(1720, 700, Color.White))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Face), 688, 496, 283, 52);
                }
                check("negative: Play-size face bar on paper, no text", PlayButtonDetector.Find(img) == null);
            }

            using (Bitmap img = Canvas(1720, 700, Grass))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Color.White), 550, 300, 550, 220);
                    g.FillRectangle(new SolidBrush(Red), 600, 400, 195, 49);
                    g.FillRectangle(new SolidBrush(Face), 797, 400, 175, 49);
                    DrawCentredText(g, "Accept", new Rectangle(797, 400, 175, 49), 22);
                }
                check("negative: Accept mock (green 3.6:1 beside red)", PlayButtonDetector.Find(img) == null);
            }

            using (Bitmap img = Canvas(1720, 700, Color.White))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Red), 400, 496, 285, 52);
                    g.FillRectangle(new SolidBrush(Face), 688, 496, 283, 52);
                    DrawCentredText(g, "Play!", new Rectangle(688, 496, 283, 52), 26);
                }
                check("negative: Play bar with red bar immediately left (red veto)", PlayButtonDetector.Find(img) == null);
            }

            using (Bitmap img = Copy(_a))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Color.White), 688, 497, 283, 52);
                }
                check("negative: fixture A with the Play rect erased (Unlock remains)", PlayButtonDetector.Find(img) == null);
            }

            using (Bitmap img = Copy(_a))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Grass), 665, 115, 385, 460);
                }
                check("negative: fixture A with the panel replaced by grass", PlayButtonDetector.Find(img) == null);
            }
        }

        // ----------------------------------------------------------------
        // Detector: synthetic positive, not tied to the fixture pixels
        // ----------------------------------------------------------------
        private static void SyntheticPositive(Action<string, bool> check)
        {
            using (Bitmap img = Canvas(1720, 700, Backdrop))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.FillRectangle(new SolidBrush(Color.White), 675, 80, 371, 540);
                    g.FillRectangle(new SolidBrush(Face), 720, 490, 280, 52);
                    g.FillRectangle(new SolidBrush(Lip), 720, 534, 280, 8);
                    DrawCentredText(g, "Play!", new Rectangle(720, 490, 280, 52), 26);
                }
                PlayButtonMatch m = PlayButtonDetector.Find(img);
                check("synthetic Play bar found", m != null);
                check("synthetic Play bar centre within 6 px of drawn centre",
                    m != null && Near(m.Centre, 860, 516, 6, 6));
            }
        }

        // ----------------------------------------------------------------
        // IsGone
        // ----------------------------------------------------------------
        private static void IsGoneChecks(Action<string, bool> check)
        {
            check("IsGone null is false", !PlayButtonDetector.IsGone(null));
            check("IsGone fixture is false", !PlayButtonDetector.IsGone(_a));
            using (Bitmap black = Canvas(1720, 700, Color.Black))
                check("IsGone black frame is true", PlayButtonDetector.IsGone(black));
        }

        // ----------------------------------------------------------------
        // Timing
        // ----------------------------------------------------------------
        private static void TimingCheck(Action<string, bool> check)
        {
            using (Bitmap big = Resize(_a, 2.0))
            {
                Stopwatch sw = Stopwatch.StartNew();
                PlayButtonDetector.Find(big);
                sw.Stop();
                check("Find on 3440x1400 under 1500 ms (" + sw.ElapsedMilliseconds + " ms)", sw.ElapsedMilliseconds < 1500);
            }
        }

        // ----------------------------------------------------------------
        // AutoPlaySession state machine (fake clock and host)
        // ----------------------------------------------------------------
        private static void StateMachine(Action<string, bool> check)
        {
            Rectangle frameRect = new Rectangle(0, 0, 1720, 700);

            // a. T,T then confirmed
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TT");
                h.Results.Add(Confirmed());
                List<string> logs = new List<string>();
                AutoPlaySession s = new AutoPlaySession(10, h, clk, logs.Add);
                AutoPlayState st = s.Run(CancellationToken.None);
                check("a: confirmed click ends Done", st == AutoPlayState.Done);
                check("a: one attempt", s.Attempts == 1);
                check("a: one click", h.Clicks == 1);
                check("a: click at the fixture centre", h.Clicks == 1 && Near(h.ClickMatches[0].Centre, 829, 520, 12, 10));
                check("a: success log names the method", ContainsText(logs, "PostMessage"));
            }

            // b. B forever: timed out, no clicks, about TimeoutMs / PollMs polls
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("B");
                AutoPlaySession s = new AutoPlaySession(11, h, clk, null);
                check("b: black frames time out", s.Run(CancellationToken.None) == AutoPlayState.TimedOut);
                check("b: no clicks", h.Clicks == 0);
                int expected = AutoPlaySession.Timing.TimeoutMs / AutoPlaySession.Timing.PollMs;
                check("b: poll count about TimeoutMs/PollMs", Math.Abs(h.Captures - expected) <= 2);
            }

            // c. T forever, clicks never confirmed: three clicks then GaveUp
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("T");
                h.Results.Add(Unconfirmed());
                AutoPlaySession s = new AutoPlaySession(12, h, clk, null);
                check("c: never confirmed ends GaveUp", s.Run(CancellationToken.None) == AutoPlayState.GaveUp);
                check("c: exactly 3 clicks", h.Clicks == 3);
                for (int i = 0; i < 5; i++) s.Step();
                check("c: no 4th click after GaveUp", h.Clicks == 3);
                bool allInside = true;
                foreach (PlayButtonMatch m in h.ClickMatches)
                {
                    if (!m.Bounds.Contains(m.Centre) || !frameRect.Contains(m.Centre)) allInside = false;
                }
                check("l: every click point inside the frame and the match bounds", allInside);
            }

            // d. T,T unconfirmed click, then B: Done with one attempt
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TTB");
                h.Results.Add(Unconfirmed());
                AutoPlaySession s = new AutoPlaySession(13, h, clk, null);
                check("d: late gone after a click is Done", s.Run(CancellationToken.None) == AutoPlayState.Done);
                check("d: one attempt", s.Attempts == 1);
            }

            // e. T,B,B before any click: dismissed
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TBB");
                AutoPlaySession s = new AutoPlaySession(14, h, clk, null);
                check("e: user pressed Play, Dismissed", s.Run(CancellationToken.None) == AutoPlayState.Dismissed);
                check("e: no clicks", h.Clicks == 0);
            }

            // f. N forever: null frames are not 'gone'
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("N");
                AutoPlaySession s = new AutoPlaySession(15, h, clk, null);
                check("f: null frames time out", s.Run(CancellationToken.None) == AutoPlayState.TimedOut);
                check("f: no clicks", h.Clicks == 0);
            }

            // g. T, null, T: the stable count survives the null capture
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TNT");
                h.Results.Add(Confirmed());
                AutoPlaySession s = new AutoPlaySession(16, h, clk, null);
                check("g: confirmed after T,N,T", s.Run(CancellationToken.None) == AutoPlayState.Done);
                check("g: one click", h.Clicks == 1);
                check("g: click on the second T (capture 3)", h.ClickCapture == 3);
            }

            // h. Moving button: alternating positions never clicked until two equal in a row
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TSTSTSTSTT");
                h.Results.Add(Confirmed());
                AutoPlaySession s = new AutoPlaySession(17, h, clk, null);
                s.Run(CancellationToken.None);
                check("h: moving button not clicked early", h.ClickCapture == 10);
                check("h: one click after two equal positions", h.Clicks == 1);
            }

            // i. User active twice, then confirmed: not counted, logged once
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("TT");
                h.Results.Add(UserActive());
                h.Results.Add(UserActive());
                h.Results.Add(Confirmed());
                List<string> logs = new List<string>();
                AutoPlaySession s = new AutoPlaySession(18, h, clk, logs.Add);
                check("i: confirmed after user-active", s.Run(CancellationToken.None) == AutoPlayState.Done);
                check("i: user-active not counted as an attempt", s.Attempts == 1);
                check("i: three Click calls in total", h.Clicks == 3);
                check("i: 'using the mouse' logged exactly once", CountText(logs, "you are using the mouse or keyboard") == 1);
            }

            // j. Window gone
            {
                FakeClock clk = new FakeClock();
                FakeHost h = Host("T");
                h.Alive = false;
                AutoPlaySession s = new AutoPlaySession(19, h, clk, null);
                check("j: window gone ends WindowGone", s.Run(CancellationToken.None) == AutoPlayState.WindowGone);
                check("j: no clicks", h.Clicks == 0);
            }

            // k. Cancelled from inside a click
            {
                FakeClock clk = new FakeClock();
                CancellationTokenSource cts = new CancellationTokenSource();
                FakeHost h = Host("TT");
                h.Results.Add(Unconfirmed());
                h.OnClick = cts.Cancel;
                AutoPlaySession s = new AutoPlaySession(20, h, clk, null);
                check("k: cancelled ends Cancelled", s.Run(cts.Token) == AutoPlayState.Cancelled);
                check("k: no further clicks", h.Clicks == 1);
                cts.Dispose();
            }
        }

        // ----------------------------------------------------------------
        // AutoPlayManager
        // ----------------------------------------------------------------
        private static void ManagerChecks(Action<string, bool> check)
        {
            FakeClock clk = new FakeClock();
            List<string> logs = new List<string>();
            AutoPlayManager mgr = new AutoPlayManager(clk, logs.Add);
            mgr.RunInline = true;

            check("m: first Start true", mgr.Start(10, Host("TT", Confirmed())));
            check("m: second Start for the same PID false (one-shot)", !mgr.Start(10, Host("TT", Confirmed())));
            check("m: WasStarted true", mgr.WasStarted(10));
            check("m: Start with pid 0 false", !mgr.Start(0, Host("TT", Confirmed())));
            check("m: Start with pid -3 false", !mgr.Start(-3, Host("TT", Confirmed())));
            check("m: Start with null host false", !mgr.Start(21, null));
            check("m: inline sessions leave nothing running", mgr.RunningCount == 0);

            mgr.Enabled = false;
            check("m: disabled manager refuses Start", !mgr.Start(11, Host("TT", Confirmed())));
            check("m: Enabled reads back false", !mgr.Enabled);
            mgr.Dispose();
            check("m: Start after Dispose false", !mgr.Start(12, Host("TT", Confirmed())));

            // Threaded: a host whose capture keeps running until the manager cancels.
            AutoPlayManager tm = new AutoPlayManager(new SystemAutoPlayClock(), null);
            BlockingHost blocking = new BlockingHost();
            check("m: threaded Start true", tm.Start(22, blocking));
            check("m: threaded session counted as running", tm.RunningCount == 1);
            Stopwatch sw = Stopwatch.StartNew();
            tm.CancelAll();
            while (tm.RunningCount > 0 && sw.ElapsedMilliseconds < 2000) Thread.Sleep(10);
            check("m: threaded CancelAll ends within 2 s", tm.RunningCount == 0 && sw.ElapsedMilliseconds < 2000);
            tm.Dispose();
        }

        // ----------------------------------------------------------------
        // AutoPlayVerify.WaitGone
        // ----------------------------------------------------------------
        private static void WaitGoneChecks(Action<string, bool> check)
        {
            FakeClock c1 = new FakeClock();
            FrameSource fs1 = new FrameSource("TTB");
            check("WaitGone T,T,B is gone", AutoPlayVerify.WaitGone(fs1.Next, c1, 2500, 300, CancellationToken.None));

            FakeClock c2 = new FakeClock();
            FrameSource fs2 = new FrameSource("N");
            long t2 = c2.NowMs;
            check("WaitGone all null times out false", !AutoPlayVerify.WaitGone(fs2.Next, c2, 2500, 300, CancellationToken.None));
            check("WaitGone null-only elapsed within timeout + step", c2.NowMs - t2 <= 2500 + 300);

            FakeClock c3 = new FakeClock();
            FrameSource fs3 = new FrameSource("T");
            long t3 = c3.NowMs;
            check("WaitGone all present is false", !AutoPlayVerify.WaitGone(fs3.Next, c3, 2500, 300, CancellationToken.None));
            check("WaitGone present elapsed within timeout + step", c3.NowMs - t3 <= 2500 + 300);
        }

        // ----------------------------------------------------------------
        // Fakes
        // ----------------------------------------------------------------
        private sealed class FakeClock : IAutoPlayClock
        {
            public long Now;

            public long NowMs { get { return Now; } }

            public bool Sleep(int ms, CancellationToken ct)
            {
                Now += ms;
                return !ct.IsCancellationRequested;
            }
        }

        // Scripted frames: 'T' fixture A, 'S' fixture A shifted 60 px, 'B' black, 'N' null.
        // The last entry repeats.
        private sealed class FrameSource
        {
            private readonly string _script;
            private int _i;

            public FrameSource(string script) { _script = script; }

            public Bitmap Next()
            {
                char c = _script[Math.Min(_i, _script.Length - 1)];
                _i++;
                return MakeFrame(c);
            }
        }

        private sealed class FakeHost : IAutoPlayHost
        {
            public string Script = "T";
            public bool Alive = true;
            public int Captures;
            public int Clicks;
            public int ClickCapture = -1;
            public readonly List<PlayButtonMatch> ClickMatches = new List<PlayButtonMatch>();
            public readonly List<AutoPlayClickResult> Results = new List<AutoPlayClickResult>();
            public Action OnClick;
            private int _resultIndex;

            public bool WindowAlive() { return Alive; }

            public Bitmap Capture()
            {
                char c = Script[Math.Min(Captures, Script.Length - 1)];
                Captures++;
                return MakeFrame(c);
            }

            public AutoPlayClickResult Click(PlayButtonMatch m)
            {
                Clicks++;
                ClickCapture = Captures;
                ClickMatches.Add(m);
                if (OnClick != null) OnClick();
                if (Results.Count == 0) return Unconfirmed();
                int i = Math.Min(_resultIndex, Results.Count - 1);
                _resultIndex++;
                return Results[i];
            }
        }

        private sealed class BlockingHost : IAutoPlayHost
        {
            public bool WindowAlive() { return true; }

            public Bitmap Capture()
            {
                Thread.Sleep(20);
                return null;
            }

            public AutoPlayClickResult Click(PlayButtonMatch m)
            {
                return Unconfirmed();
            }
        }

        private static FakeHost Host(string script, params AutoPlayClickResult[] results)
        {
            FakeHost h = new FakeHost();
            h.Script = script;
            foreach (AutoPlayClickResult r in results) h.Results.Add(r);
            return h;
        }

        private static AutoPlayClickResult Confirmed()
        {
            return new AutoPlayClickResult { Delivered = true, Confirmed = true, Method = "PostMessage" };
        }

        private static AutoPlayClickResult Unconfirmed()
        {
            return new AutoPlayClickResult { Delivered = true, Confirmed = false, Method = null, Error = "no change" };
        }

        private static AutoPlayClickResult UserActive()
        {
            return new AutoPlayClickResult { Delivered = false, UserActive = true };
        }

        private static Bitmap MakeFrame(char code)
        {
            switch (code)
            {
                case 'T': return Copy(_a);
                case 'S': return Shifted(_a, 60);
                case 'B': return Canvas(1720, 700, Color.Black);
                default: return null;
            }
        }

        // ----------------------------------------------------------------
        // Helpers
        // ----------------------------------------------------------------
        private static string FindRoot()
        {
            string[] starts = { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() };
            foreach (string start in starts)
            {
                string dir = Path.GetFullPath(start);
                while (dir != null)
                {
                    string clean = dir.TrimEnd('\\', '/');
                    if (File.Exists(Path.Combine(dir, "tests", "fixtures", FixtureA))) return clean;
                    if (string.Equals(Path.GetFileName(clean), "tests", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(dir, "fixtures", FixtureA)))
                    {
                        return Path.GetDirectoryName(clean);
                    }
                    dir = Path.GetDirectoryName(clean);
                }
            }
            throw new Exception("PlayButtonTests: fixtures not found");
        }

        private static Bitmap Load(string path)
        {
            if (!File.Exists(path)) throw new Exception("PlayButtonTests: missing fixture " + path);
            using (Bitmap src = new Bitmap(path))
            {
                return Copy(src);
            }
        }

        private static Bitmap Copy(Bitmap src)
        {
            Bitmap b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }
            return b;
        }

        private static Bitmap Canvas(int w, int h, Color c)
        {
            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(c);
            }
            return b;
        }

        private static Bitmap Shifted(Bitmap src, int dx)
        {
            Bitmap b = Canvas(src.Width, src.Height, Color.Black);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.DrawImage(src, dx, 0);
            }
            return b;
        }

        private static Bitmap Resize(Bitmap src, double scale)
        {
            return Resize(src, (int)Math.Round(src.Width * scale), (int)Math.Round(src.Height * scale));
        }

        private static Bitmap Resize(Bitmap src, int w, int h)
        {
            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, w, h);
            }
            return b;
        }

        private static void FillRounded(Graphics g, Rectangle r, int radius, Color c)
        {
            int d = radius * 2;
            using (GraphicsPath p = new GraphicsPath())
            using (SolidBrush br = new SolidBrush(c))
            {
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                g.FillPath(br, p);
            }
        }

        private static void DrawCentredText(Graphics g, string text, Rectangle r, float pixels)
        {
            using (Font f = new Font("Arial", pixels, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(text, f, Brushes.White, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            }
        }

        private static bool Near(Point p, int x, int y, int tx, int ty)
        {
            return Math.Abs(p.X - x) <= tx && Math.Abs(p.Y - y) <= ty;
        }

        private static bool InPlayRect(Point p)
        {
            return p.X >= 688 && p.X <= 970 && p.Y >= 490 && p.Y <= 552;
        }

        private static bool ContainsText(List<string> lines, string text)
        {
            return CountText(lines, text) > 0;
        }

        private static int CountText(List<string> lines, string text)
        {
            int n = 0;
            foreach (string l in lines)
            {
                if (l.IndexOf(text, StringComparison.Ordinal) >= 0) n++;
            }
            return n;
        }
    }
}
