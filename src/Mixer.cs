using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Clutch
{
    class Mixer : IDisposable
    {
        const int Rate = 48000, Block = 960, Count = 5, HeaderSize = 48, Channels = 2;
        const double DeviceDelay = 0.03, Tolerance = 0.05;

        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Format { public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra; }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int device, ref Format fmt, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutSetVolume(IntPtr h, uint volume);

        readonly FileStream[] files;
        readonly float[] gains, applied, levels;
        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread thread;
        volatile bool closing;
        bool playing; double position, positionAt;

        IntPtr device = IntPtr.Zero;
        readonly IntPtr[] headers = new IntPtr[Count], data = new IntPtr[Count];
        readonly float[][] peaks = new float[Count][];
        int head, queued; long cursor = -1; double retryAt;

        public static Mixer Load(string clip, int[] tracks)
        {
            FileStream[] open = new FileStream[tracks.Length];
            string[] names = new string[tracks.Length];
            string args = "-y -hide_banner -loglevel error -i " + FFmpeg.Q(clip); bool any = false;
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i] < 0) continue;
                any = true; names[i] = Paths.NewTemp(".pcm");
                args += " -map 0:a:" + tracks[i] + " -af aresample=" + Rate + ":async=1:first_pts=0 -ac " + Channels + " -f s16le " + FFmpeg.Q(names[i]);
            }
            if (!any) return null;
            try
            {
                FFmpeg.Result r = FFmpeg.Run(FFmpeg.Exe, args, 120000, null);
                if (r.Exit != 0) throw new Exception(Encoder.Short(r.Err));
                for (int i = 0; i < names.Length; i++)
                    if (names[i] != null) open[i] = new FileStream(names[i], FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.DeleteOnClose);
                return new Mixer(open);
            }
            catch (Exception ex)
            {
                Log.Info("Trim audio", ex.Message);
                foreach (FileStream f in open) if (f != null) f.Dispose();
                foreach (string n in names) if (n != null) try { File.Delete(n); } catch { }
                return null;
            }
        }

        Mixer(FileStream[] open)
        {
            files = open;
            gains = new float[files.Length]; applied = new float[files.Length]; levels = new float[files.Length];
            for (int i = 0; i < files.Length; i++) gains[i] = applied[i] = 1;
            for (int i = 0; i < Count; i++) peaks[i] = new float[files.Length];
            thread = new Thread(Loop); thread.IsBackground = true; thread.Name = "Trim mixer"; thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        static double Now() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }

        public void SetGain(int track, float gain) { lock (gate) gains[track] = gain; }
        public float Level(int track) { lock (gate) return levels[track]; }

        public void Sync(bool play, double pos)
        {
            lock (gate)
            {
                bool changed = play != playing;
                playing = play; position = pos; positionAt = Now();
                if (!changed) return;
            }
            wake.Set();
        }

        public void Dispose()
        {
            closing = true; wake.Set();
            if (thread.Join(1000)) wake.Dispose();
        }

        void Loop()
        {
            try
            {
                while (!closing)
                {
                    bool play; double pos;
                    lock (gate)
                    {
                        double age = Now() - positionAt;
                        play = playing && age < 2; pos = position + age;
                    }
                    if (!play) { Halt(); wake.WaitOne(200); continue; }
                    if (device == IntPtr.Zero && !OpenDevice()) { wake.WaitOne(200); continue; }
                    Collect();
                    while (queued < Count && device != IntPtr.Zero) Queue(pos);
                    wake.WaitOne(5);
                }
            }
            catch (Exception ex) { Log.Error("Trim audio", ex); }
            finally
            {
                CloseDevice();
                foreach (FileStream f in files) if (f != null) f.Dispose();
            }
        }

        bool OpenDevice()
        {
            if (Now() < retryAt) return false;
            retryAt = Now() + 1;
            Format f = new Format(); f.Tag = 1; f.Channels = Channels; f.Rate = Rate; f.Bits = 16; f.Align = 4; f.Bytes = Rate * 4;
            if (waveOutOpen(out device, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) { device = IntPtr.Zero; return false; }
            waveOutSetVolume(device, 0xFFFFFFFF);
            for (int i = 0; i < Count; i++)
            {
                data[i] = Marshal.AllocHGlobal(Block * 4); headers[i] = Marshal.AllocHGlobal(HeaderSize);
                for (int k = 0; k < HeaderSize; k++) Marshal.WriteByte(headers[i], k, 0);
                Marshal.WriteIntPtr(headers[i], 0, data[i]); Marshal.WriteInt32(headers[i], 8, Block * 4);
                waveOutPrepareHeader(device, headers[i], HeaderSize);
            }
            head = queued = 0; cursor = -1;
            return true;
        }

        void CloseDevice()
        {
            if (device == IntPtr.Zero) return;
            waveOutReset(device);
            for (int i = 0; i < Count; i++)
            {
                waveOutUnprepareHeader(device, headers[i], HeaderSize);
                Marshal.FreeHGlobal(headers[i]); Marshal.FreeHGlobal(data[i]); headers[i] = data[i] = IntPtr.Zero;
            }
            waveOutClose(device); device = IntPtr.Zero; queued = 0;
        }

        void Halt()
        {
            if (queued > 0 && device != IntPtr.Zero) waveOutReset(device);
            queued = 0; cursor = -1;
            lock (gate) Array.Clear(levels, 0, levels.Length);
        }

        void Collect()
        {
            while (queued > 0 && (Marshal.ReadInt32(headers[head], 24) & 1) != 0) { head = (head + 1) % Count; queued--; }
            lock (gate) for (int i = 0; i < levels.Length; i++) levels[i] = queued > 0 ? peaks[head][i] : 0;
        }

        void Queue(double pos)
        {
            long target = (long)((pos + DeviceDelay) * Rate) + queued * Block;
            bool jumped = cursor < 0 || Math.Abs(cursor - target) > Tolerance * Rate;
            if (jumped) cursor = Math.Max(0, target);
            int slot = (head + queued) % Count;
            Fill(slot, jumped);
            cursor += Block;
            if (waveOutWrite(device, headers[slot], HeaderSize) != 0) { CloseDevice(); return; }
            queued++;
        }

        readonly byte[] raw = new byte[Block * 4];
        readonly float[] sum = new float[Block * Channels];
        readonly short[] mixed = new short[Block * Channels];

        void Fill(int slot, bool fadeIn)
        {
            Array.Clear(sum, 0, sum.Length);
            for (int t = 0; t < files.Length; t++)
            {
                peaks[slot][t] = 0;
                if (files[t] == null) continue;
                float to; lock (gate) to = gains[t];
                float from = applied[t], peak = 0; applied[t] = to;
                files[t].Position = cursor * 4;
                int got = 0, n; while (got < raw.Length && (n = files[t].Read(raw, got, raw.Length - got)) > 0) got += n;
                for (int i = 0; i < got / 2; i++)
                {
                    float v = (short)(raw[i * 2] | raw[i * 2 + 1] << 8) / 32768f * (from + (to - from) * i / sum.Length);
                    sum[i] += v; peak = Math.Max(peak, Math.Abs(v));
                }
                peaks[slot][t] = peak;
            }
            for (int i = 0; i < sum.Length; i++)
            {
                float v = sum[i] * 32767f; if (fadeIn) v *= Math.Min(1f, i / 480f);
                mixed[i] = (short)Math.Max(-32768, Math.Min(32767, v));
            }
            Marshal.Copy(mixed, 0, data[slot], mixed.Length);
        }
    }

    class LevelBar : Ctl
    {
        float shown;

        public void Feed(float level)
        {
            float want = level <= 0.0001f ? 0 : (float)Math.Max(0, Math.Min(1, (20 * Math.Log10(level) + 50) / 50));
            float next = Math.Max(want, shown - 0.05f);
            if (Math.Abs(next - shown) < 0.002f) return;
            shown = next; Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e); RectangleF r = new RectangleF(0, 0, Width, Height);
            Ui.FillRound(g, r, Height / 2f, C.Control);
            float w = shown * Width; if (w < Height) return;
            Ui.FillRound(g, new RectangleF(0, 0, w, Height), Height / 2f, C.Text);
        }
    }
}
