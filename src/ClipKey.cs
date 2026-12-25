using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Clutch
{
    class KeyHold
    {
        public Action Clip;
        public Action<double> TooShort;
        public double Need;
        public bool Down { get; private set; }
        double since;
        bool fired;

        public void Press(double now)
        {
            if (Down) return;
            Down = true; since = now; fired = false;
            Check(now);
        }

        public void Check(double now)
        {
            if (!Down || fired || now - since < Need) return;
            fired = true; Clip();
        }

        public void Release(double now)
        {
            if (!Down) return;
            Check(now); Down = false;
            if (!fired) TooShort(now - since);
        }

        public void Reset() { Down = false; }
    }

    static class ClipKey
    {
        const int WM_INPUT = 0xFF, WM_QUITKEY = 0x8001, Hotkeys = 8;
        static MainForm main;
        static volatile bool paused;
        static IntPtr handle;
        static Thread thread;
        static KeyWindow window;
        static readonly bool selfElevated = IsElevated(Process.GetCurrentProcess().Id);
        static int presses, clips, shorts;
        static double lastShort;
        static volatile bool listening, blocked, refused;

        public static string Describe()
        {
            return (listening ? "listening" : "not listening") + (blocked ? ", app in front runs as admin" : "") + (refused ? ", another app owns the key" : "")
                + ", " + presses + " presses, " + clips + " clips, " + shorts + " let go too soon" + (shorts > 0 ? " (last after " + lastShort.ToString("0.00") + " s)" : "");
        }

        public static void Start(MainForm m)
        {
            main = m; paused = false;
            if (Program.DevRun || !m.IsHandleCreated || thread != null) return;
            ManualResetEvent ready = new ManualResetEvent(false);
            thread = new Thread(delegate ()
            {
                try
                {
                    window = new KeyWindow(); handle = window.Handle;
                    ready.Set();
                    Application.Run();
                }
                catch (Exception ex) { Log.Error("Clip key", ex); }
                finally { ready.Set(); }
            });
            thread.IsBackground = true; thread.Name = "Clip key"; thread.Priority = ThreadPriority.Highest;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne(3000);
        }

        public static void Pause() { paused = true; }

        public static void Stop()
        {
            if (thread == null) return;
            if (handle != IntPtr.Zero) Native.PostMessage(handle, WM_QUITKEY, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
            thread = null; handle = IntPtr.Zero;
        }

        class KeyWindow : NativeWindow
        {
            readonly KeyHold hold = new KeyHold();
            readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer(), poll = new System.Windows.Forms.Timer();
            readonly byte[] raw = new byte[128];
            readonly int header = 8 + 2 * IntPtr.Size;
            int lastPid = -1, hotVk, hotMods;
            bool hotOn, ignore, rawDown, sent;
            double lastRaw = -10, lastEnd = -10;
            string heard = "";

            public KeyWindow()
            {
                CreateParams p = new CreateParams(); p.Parent = (IntPtr)(-3); CreateHandle(p);
                hold.Clip = Fire; hold.TooShort = Short;
                watch.Interval = 500; watch.Tick += delegate { Watch(); }; watch.Start();
                poll.Interval = 20; poll.Tick += delegate { Step(false); };
                Listen(); Watch(); poll.Start();
            }

            static double Now { get { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; } }

            void Listen()
            {
                Native.RawDevice[] d = new Native.RawDevice[1];
                d[0].Page = 1; d[0].Usage = 6; d[0].Flags = 0x100; d[0].Target = Handle;
                bool ok = Native.RegisterRawInputDevices(d, 1, Marshal.SizeOf(typeof(Native.RawDevice)));
                if (!ok && lastPid == -1) Log.Error("Clip key", "Couldn't listen for keys (" + Marshal.GetLastWin32Error() + "); using a regular hotkey instead.");
                listening = ok;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_INPUT) ReadKey(m.LParam);
                else if (m.Msg == Native.WM_HOTKEY) { Hotkey(); return; }
                else if (m.Msg == WM_QUITKEY)
                {
                    watch.Dispose(); poll.Dispose(); SetHotkey(false); listening = false;
                    DestroyHandle(); Application.ExitThread(); return;
                }
                base.WndProc(ref m);
            }

            void ReadKey(IntPtr input)
            {
                int size = raw.Length;
                int got = Native.GetRawInputData(input, 0x10000003, raw, ref size, header);
                if (got < header + 8 || BitConverter.ToInt32(raw, 0) != 1) return;
                int vk = BitConverter.ToUInt16(raw, header + 6);
                if (vk != Settings.Cur.HotkeyVk) return;
                bool up = (raw[header + 2] & 1) != 0;
                sent = IntPtr.Size == 8 ? BitConverter.ToInt64(raw, 8) == 0 : BitConverter.ToInt32(raw, 8) == 0;
                lastRaw = Now; rawDown = !up;
                Step(up);
            }

            void Step(bool rawUp)
            {
                double now = Now;
                bool seen = Held(Settings.Cur.HotkeyVk), told = rawDown && now - lastRaw < 1.2;
                if (rawUp) seen = false;
                if (!seen && !told)
                {
                    ignore = false; rawDown = false;
                    if (hold.Down) { hold.Release(now); lastEnd = now; }
                    return;
                }
                if (paused) { ignore = true; hold.Reset(); return; }
                if (ignore) return;
                if (hold.Down) { if (told && sent) hold.Need = 0; hold.Check(now); return; }
                if (now - lastEnd < 0.05) return;
                Press(now, told ? "message" : "state");
            }

            void Press(double now, string how)
            {
                int need = Settings.Cur.HotkeyMods;
                if ((HeldMods() & need) != need) return;
                presses++; heard = how;
                hold.Need = Settings.Cur.HoldClip && !(how == "message" && sent) ? Settings.Cur.HoldSeconds : 0;
                hold.Press(now);
            }

            void Hotkey()
            {
                double now = Now;
                if (paused || hold.Down || now - lastRaw < 1 || now - lastEnd < 1 || Held(Settings.Cur.HotkeyVk)) return;
                presses++; lastEnd = now; heard = "hotkey"; Fire();
            }

            void Fire()
            {
                clips++;
#if DEV
                Note("clip, recorder " + Recorder.Now);
#endif
                try { main.BeginInvoke((MethodInvoker)main.SaveClip); } catch { }
            }

#if DEV
            void Note(string what)
            {
                int pid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                string app = ""; try { using (Process p = Process.GetProcessById(pid)) app = p.ProcessName; } catch { }
                Log.Info("Clip key", what + ", heard by " + heard + (heard == "message" && sent ? " (sent by an app)" : "") + ", front " + app);
            }
#endif

            void Short(double secs)
            {
                shorts++; lastShort = secs;
#if DEV
                Note("let go after " + secs.ToString("0.00") + " s");
#endif
                try { main.BeginInvoke((MethodInvoker)delegate { main.ClipKeyTooShort(secs); }); } catch { }
            }

            void Watch()
            {
                if (!listening) Listen();
                int pid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                if (pid != lastPid) { lastPid = pid; blocked = !selfElevated && pid != 0 && IsElevated(pid); }
                SetHotkey(!paused && (blocked || !listening));
            }

            void SetHotkey(bool on)
            {
                int vk = Settings.Cur.HotkeyVk, mods = Settings.Cur.HotkeyMods;
                if (on && hotOn && vk == hotVk && mods == hotMods) return;
                if (!on && !hotOn) return;
                for (int i = 0; i < Hotkeys; i++) Native.UnregisterHotKey(Handle, i + 1);
                hotOn = false; refused = false;
                if (!on) return;
                hotVk = vk; hotMods = mods; hotOn = true;
                refused = !Native.RegisterHotKey(Handle, 1, (uint)mods | Native.MOD_NOREPEAT, (uint)vk);
                for (int i = 1; i < Hotkeys; i++) if ((i & mods) == 0) Native.RegisterHotKey(Handle, i + 1, (uint)(mods | i) | Native.MOD_NOREPEAT, (uint)vk);
            }
        }

        static bool Held(int vk) { return (Native.GetAsyncKeyState(vk) & 0x8000) != 0; }
        static int HeldMods()
        {
            return (Held(0x12) ? 1 : 0) | (Held(0x11) ? 2 : 0) | (Held(0x10) ? 4 : 0) | (Held(0x5B) || Held(0x5C) ? 8 : 0);
        }

        static bool IsElevated(int pid)
        {
            IntPtr h = Native.OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return true;
            try
            {
                IntPtr tok;
                if (!Native.OpenProcessToken(h, 8, out tok)) return true;
                try { int elev, len; return !Native.GetTokenInformation(tok, 20, out elev, 4, out len) || elev != 0; }
                finally { Native.CloseHandle(tok); }
            }
            finally { Native.CloseHandle(h); }
        }
    }
}
