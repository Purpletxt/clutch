using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Clutch
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr client);
        void UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore props);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid fmtid; public int pid; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, IntPtr pv);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        void GetBufferSize(out int frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out int padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long qpcPosition);
        void ReleaseBuffer(int frames);
        void GetNextPacketSize(out int frames);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    class AudioDevice { public string Id = "", Name = ""; }

    static class AudioDevices
    {
        public static List<AudioDevice> List(int flow)
        {
            List<AudioDevice> list = new List<AudioDevice>();
            try
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                IMMDeviceCollection col; en.EnumAudioEndpoints(flow, 1, out col);
                int n; col.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    IMMDevice d; col.Item(i, out d);
                    AudioDevice a = new AudioDevice(); d.GetId(out a.Id); a.Name = FriendlyName(d);
                    list.Add(a);
                    Marshal.ReleaseComObject(d);
                }
                Marshal.ReleaseComObject(col); Marshal.ReleaseComObject(en);
            }
            catch (Exception ex) { Log.Error("Audio devices", ex); }
            return list;
        }

        public static string FriendlyName(IMMDevice d)
        {
            IntPtr pv = Marshal.AllocCoTaskMem(32);
            try
            {
                for (int i = 0; i < 32; i++) Marshal.WriteByte(pv, i, 0);
                IPropertyStore ps; d.OpenPropertyStore(0, out ps);
                PropertyKey k = new PropertyKey(); k.fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"); k.pid = 14;
                ps.GetValue(ref k, pv);
                string name = Marshal.ReadInt16(pv) == 31 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(pv, 8)) : "";
                Native.PropVariantClear(pv);
                Marshal.ReleaseComObject(ps);
                return name ?? "";
            }
            catch { return ""; }
            finally { Marshal.FreeCoTaskMem(pv); }
        }
    }

    class AudioSource
    {
        public readonly bool Loopback; public readonly string Label;
        readonly object control = new object(), gate = new object();
        string deviceId = "", lastProblem = ""; int seconds, targetPid; bool exclude;
        Thread thread; volatile bool running; volatile int session;
        short[] ring; long written; int capacity, dry; double t0 = -1; public int Rate;
        public volatile float Level;
        public volatile string Error = "";
        public volatile string DeviceName = "";

        public AudioSource(bool loopback, string label) { Loopback = loopback; Label = label; }

        public bool Running { get { return running; } }
        bool Live(int id) { return running && session == id; }

        public void StartProcess(int pid, bool excludeTree, int bufferSeconds) { Begin("", pid, excludeTree, bufferSeconds + 10); }
        public void Start(string id, int bufferSeconds) { Begin(id ?? "", 0, false, bufferSeconds + 10); }

        void Begin(string id, int pid, bool excludeTree, int keepSeconds)
        {
            lock (control)
            {
                bool sameKind = running && seconds == keepSeconds && targetPid == 0 && pid == 0;
                if (running && thread != null && thread.IsAlive && deviceId == id && targetPid == pid && exclude == excludeTree && seconds == keepSeconds) return;
                End(sameKind);
                deviceId = id; targetPid = pid; exclude = excludeTree; seconds = keepSeconds;
                Error = ""; lastProblem = ""; dry = 0; running = true;
                int mine = ++session;
                thread = new Thread(delegate () { Loop(mine); }); thread.IsBackground = true; thread.Name = "Audio " + Label;
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Priority = ThreadPriority.AboveNormal;
                thread.Start();
            }
        }

        public void Stop() { lock (control) if (running) End(false); }

        void End(bool keepHistory)
        {
            running = false; session++;
            if (thread != null) { thread.Join(1500); thread = null; }
            if (!keepHistory) lock (gate) { ring = null; written = 0; t0 = -1; Rate = 0; }
            Level = 0;
        }

        public bool Covers(double t) { lock (gate) return ring != null && t0 >= 0 && t0 <= t + 0.25; }

        static double Now() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }

        void Loop(int id)
        {
            int failures = 0;
            while (Live(id))
            {
                int wait = 50;
                try { if (targetPid != 0) ProcessSession(id); else CaptureSession(id); failures = 0; }
                catch (Exception ex)
                {
                    if (!Live(id)) return;
                    Error = ex.Message; Level = 0;
                    if (ex.Message != lastProblem) { lastProblem = ex.Message; Log.Info("Audio " + Label, ex.Message); }
                    wait = Math.Min(2000, 200 * ++failures);
                }
                for (int i = 0; i < wait && Live(id); i += 50) Thread.Sleep(50);
            }
        }

        static bool IsActive(IMMDevice d) { int state; d.GetState(out state); return state == 1; }

        static IMMDevice Chosen(IMMDeviceEnumerator en, string id)
        {
            if (id == "") return null;
            IMMDevice d = null;
            try { en.GetDevice(id, out d); if (IsActive(d)) return d; } catch { }
            if (d != null) Marshal.ReleaseComObject(d);
            return null;
        }

        static string DefaultId(IMMDeviceEnumerator en, int flow)
        {
            IMMDevice d; en.GetDefaultAudioEndpoint(flow, 0, out d);
            try { string id; d.GetId(out id); return id; } finally { Marshal.ReleaseComObject(d); }
        }

        void Prepare(int id, int rate)
        {
            lock (gate)
            {
                if (!Live(id)) return;
                if (ring != null && Rate == rate) return;
                int cap = rate * seconds; short[] next = new short[cap * 2]; long count = 0; double start = -1;
                if (ring != null && t0 >= 0 && written > 0)
                {
                    long oldest = Math.Max(0, written - capacity), have = written - oldest;
                    double step = Rate / (double)rate;
                    count = Math.Min(cap, (long)(have / step)); start = t0 + oldest / (double)Rate;
                    for (long i = 0; i < count; i++)
                    {
                        double at = i * step; long a = (long)at, b = Math.Min(have - 1, a + 1); float mix = (float)(at - a);
                        long sa = (oldest + a) % capacity * 2, sb = (oldest + b) % capacity * 2;
                        next[i * 2] = (short)(ring[sa] + (ring[sb] - ring[sa]) * mix);
                        next[i * 2 + 1] = (short)(ring[sa + 1] + (ring[sb + 1] - ring[sa + 1]) * mix);
                    }
                }
                ring = next; capacity = cap; written = count; t0 = start; Rate = rate;
            }
        }

        static bool TimeOf(int flags, long qpc, int frames, int rate, out double t)
        {
            double now = Now(); t = qpc / 1e7;
            if ((flags & 4) == 0 && qpc != 0 && Math.Abs(now - t) < 1) return true;
            t = now - frames / (double)rate; return false;
        }

        static void Downmix(int channels, int mask, out float[] left, out float[] right)
        {
            left = new float[channels]; right = new float[channels];
            if (channels == 1) { left[0] = right[0] = 1; return; }
            int set = 0; for (int b = 0; b < 32; b++) if ((mask >> b & 1) != 0) set++;
            if (channels == 2 || set != channels) { left[0] = 1; right[1] = 1; return; }
            int c = 0;
            for (int b = 0; b < 32 && c < channels; b++)
            {
                if ((mask >> b & 1) == 0) continue;
                switch (1 << b)
                {
                    case 0x1: left[c] = 1; break;
                    case 0x2: right[c] = 1; break;
                    case 0x4: left[c] = right[c] = 0.6f; break;
                    case 0x10: case 0x200: left[c] = 0.5f; break;
                    case 0x20: case 0x400: right[c] = 0.5f; break;
                    case 0x40: left[c] = 0.6f; break;
                    case 0x80: right[c] = 0.6f; break;
                    case 0x100: left[c] = right[c] = 0.35f; break;
                }
                c++;
            }
        }

        unsafe void CaptureSession(int id)
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            IMMDevice dev = null; IAudioClient ac = null; IAudioCaptureClient cap = null; IAudioMeterInformation meter = null;
            int flow = Loopback ? 0 : 1;
            try
            {
                dev = Chosen(en, deviceId);
                bool usingDefault = dev == null;
                if (usingDefault) en.GetDefaultAudioEndpoint(flow, 0, out dev);
                string usedId; dev.GetId(out usedId);
                string name = AudioDevices.FriendlyName(dev);
                DeviceName = usingDefault && deviceId != "" ? name + " (your chosen device isn't connected)" : name;

                Guid iidClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"); object o;
                dev.Activate(ref iidClient, 23, IntPtr.Zero, out o); ac = (IAudioClient)o;
                IntPtr fmt; ac.GetMixFormat(out fmt);
                int ch, rate, block, bits, mask = 0; bool isFloat;
                try
                {
                    int tag = Marshal.ReadInt16(fmt) & 0xFFFF;
                    ch = Marshal.ReadInt16(fmt, 2); rate = Marshal.ReadInt32(fmt, 4); block = Marshal.ReadInt16(fmt, 12); bits = Marshal.ReadInt16(fmt, 14);
                    isFloat = tag == 3;
                    if (tag == 0xFFFE)
                    {
                        byte[] g = new byte[16]; Marshal.Copy(fmt + 24, g, 0, 16); mask = Marshal.ReadInt32(fmt, 20);
                        isFloat = new Guid(g) == new Guid("00000003-0000-0010-8000-00aa00389b71");
                    }
                    ac.Initialize(0, Loopback ? 0x00020000 : 0, 5000000, 0, fmt, IntPtr.Zero);
                }
                finally { Marshal.FreeCoTaskMem(fmt); }
                Guid iidCap = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                ac.GetService(ref iidCap, out o); cap = (IAudioCaptureClient)o;
                if (Loopback)
                    try { Guid iidMeter = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"); dev.Activate(ref iidMeter, 23, IntPtr.Zero, out o); meter = (IAudioMeterInformation)o; } catch { }

                Prepare(id, rate);
                ac.Start(); Error = ""; lastProblem = "";
                float[] gl, gr; Downmix(ch, mask, out gl, out gr);
                short[] tmp = new short[0];
                float peak = 0;
                double peakAt = Now(), deviceCheck = peakAt, meterCheck = peakAt, packetAt = peakAt, heardAt = peakAt, missing = 0;

                while (Live(id))
                {
                    Thread.Sleep(10);
                    int packet; cap.GetNextPacketSize(out packet);
                    double now = Now();
                    while (packet > 0 && Live(id))
                    {
                        IntPtr data; int frames, flags; long devPos, qpc;
                        cap.GetBuffer(out data, out frames, out flags, out devPos, out qpc);
                        double t; bool exact = TimeOf(flags, qpc, frames, rate, out t);
                        if (tmp.Length < frames * 2) tmp = new short[frames * 2];
                        if ((flags & 2) != 0) Array.Clear(tmp, 0, frames * 2);
                        else
                        {
                            byte* p = (byte*)data;
                            for (int f = 0; f < frames; f++, p += block)
                            {
                                float l = 0, r = 0;
                                for (int c = 0; c < ch; c++)
                                {
                                    if (gl[c] == 0 && gr[c] == 0) continue;
                                    float s = Sample(p, c, bits, isFloat); l += s * gl[c]; r += s * gr[c];
                                }
                                float a = Math.Max(Math.Abs(l), Math.Abs(r)); if (a > peak) peak = a;
                                tmp[f * 2] = Clamp(l); tmp[f * 2 + 1] = Clamp(r);
                            }
                        }
                        cap.ReleaseBuffer(frames);
                        Put(id, tmp, frames, t, exact);
                        packetAt = now;
                        if (peak > 0) heardAt = now;
                        cap.GetNextPacketSize(out packet);
                    }
                    if (now - peakAt > 0.1) { Level = Math.Min(1f, peak); peak = 0; peakAt = now; }
                    double patience = Math.Min(60, (Loopback ? 3 : 5) * (1 + dry));
                    if (Loopback ? now - heardAt < 0.5 : now - packetAt < 0.5) { if (now - deviceCheck > 1) dry = 0; }
                    else if (!Loopback && now - packetAt > patience) { dry++; Log.Info("Audio " + Label, "No sound data from " + name + ", reconnecting"); break; }
                    if (meter != null && now - meterCheck > 0.5)
                    {
                        float loud; bool playing = meter.GetPeakValue(out loud) >= 0 && loud > 0.002f;
                        missing = playing && now - heardAt > 0.5 ? missing + (now - meterCheck) : 0;
                        meterCheck = now;
                        if (missing > patience) { dry++; Log.Info("Audio " + Label, name + " is playing but nothing was captured, reconnecting"); break; }
                    }
                    if (now - deviceCheck > 2)
                    {
                        deviceCheck = now;
                        if (usingDefault && DefaultId(en, flow) != usedId) break;
                        if (usingDefault && deviceId != "") { IMMDevice back = Chosen(en, deviceId); if (back != null) { Marshal.ReleaseComObject(back); break; } }
                    }
                }
                ac.Stop();
            }
            finally
            {
                if (meter != null) Marshal.ReleaseComObject(meter);
                if (cap != null) Marshal.ReleaseComObject(cap);
                if (ac != null) Marshal.ReleaseComObject(ac);
                if (dev != null) Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(en);
            }
        }

        void ProcessSession(int id)
        {
            const int rate = 48000;
            IAudioClient ac = ProcessLoopback.Activate(targetPid, exclude);
            IAudioCaptureClient cap = null; IntPtr fmt = IntPtr.Zero;
            AutoResetEvent ready = new AutoResetEvent(false);
            try
            {
                fmt = Marshal.AllocCoTaskMem(18);
                Marshal.WriteInt16(fmt, 0, 1); Marshal.WriteInt16(fmt, 2, 2); Marshal.WriteInt32(fmt, 4, rate); Marshal.WriteInt32(fmt, 8, rate * 4);
                Marshal.WriteInt16(fmt, 12, 4); Marshal.WriteInt16(fmt, 14, 16); Marshal.WriteInt16(fmt, 16, 0);
                ac.Initialize(0, 0x00020000 | 0x00040000 | 0x08000000 | unchecked((int)0x80000000), 5000000, 0, fmt, IntPtr.Zero);
                ac.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
                Guid iidCap = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"); object o;
                ac.GetService(ref iidCap, out o); cap = (IAudioCaptureClient)o;
                DeviceName = exclude ? "Other apps" : "Game";
                Prepare(id, rate);
                ac.Start(); Error = ""; lastProblem = "";
                short[] tmp = new short[0];
                float peak = 0; double peakAt = Now();
                while (Live(id))
                {
                    ready.WaitOne(100);
                    int packet; cap.GetNextPacketSize(out packet);
                    while (packet > 0 && Live(id))
                    {
                        IntPtr data; int frames, flags; long devPos, qpc;
                        cap.GetBuffer(out data, out frames, out flags, out devPos, out qpc);
                        double t; bool exact = TimeOf(flags, qpc, frames, rate, out t);
                        if (tmp.Length < frames * 2) tmp = new short[frames * 2];
                        if ((flags & 2) != 0) Array.Clear(tmp, 0, frames * 2);
                        else Marshal.Copy(data, tmp, 0, frames * 2);
                        cap.ReleaseBuffer(frames);
                        for (int i = 0; i < frames * 2; i += 8) { float a = Math.Abs(tmp[i] / 32768f); if (a > peak) peak = a; }
                        Put(id, tmp, frames, t, exact);
                        cap.GetNextPacketSize(out packet);
                    }
                    double now = Now();
                    if (now - peakAt > 0.1) { Level = Math.Min(1f, peak); peak = 0; peakAt = now; }
                }
                ac.Stop();
            }
            finally
            {
                if (cap != null) Marshal.ReleaseComObject(cap);
                Marshal.ReleaseComObject(ac);
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
                ready.Dispose();
            }
        }

        static unsafe float Sample(byte* frame, int c, int bits, bool isFloat)
        {
            if (isFloat) return ((float*)frame)[c];
            if (bits == 16) return ((short*)frame)[c] / 32768f;
            if (bits == 24) { byte* b = frame + c * 3; return ((b[0] << 8 | b[1] << 16 | b[2] << 24) >> 8) / 8388608f; }
            if (bits == 32) return ((int*)frame)[c] / 2147483648f;
            return 0;
        }

        static short Clamp(float v) { v *= 32767f; return (short)(v > 32767 ? 32767 : v < -32768 ? -32768 : v); }

        void Put(int id, short[] src, int frames, double t, bool exact)
        {
            lock (gate)
            {
                if (ring == null || !Live(id)) return;
                if (t0 < 0) t0 = t - (double)written / Rate;
                long expected = (long)Math.Round((t - t0) * Rate);
                int skip = 0;
                if (expected > written + (exact ? Rate / 50 : Rate / 8))
                {
                    long gap = Math.Min(expected - written, capacity);
                    for (long i = 0; i < gap; i++) { long slot = (written + i) % capacity; ring[slot * 2] = 0; ring[slot * 2 + 1] = 0; }
                    written = expected;
                }
                else if (expected < written - (exact ? Rate / 16 : Rate / 8))
                    skip = (int)Math.Min(frames, written - expected);
                for (int f = skip; f < frames; f++)
                {
                    long slot = written % capacity;
                    ring[slot * 2] = src[f * 2]; ring[slot * 2 + 1] = src[f * 2 + 1];
                    written++;
                }
            }
        }

        public bool WriteWav(double start, double end, string path)
        {
            short[] buf; int rate;
            lock (gate)
            {
                if (ring == null || t0 < 0 || Rate == 0) return false;
                rate = Rate;
                long a = (long)Math.Round((start - t0) * rate), b = (long)Math.Round((end - t0) * rate);
                if (b <= a) return false;
                long n = b - a; buf = new short[n * 2];
                long oldest = Math.Max(0, written - capacity);
                for (long i = 0; i < n; i++)
                {
                    long f = a + i;
                    if (f < oldest || f >= written) continue;
                    long slot = f % capacity; buf[i * 2] = ring[slot * 2]; buf[i * 2 + 1] = ring[slot * 2 + 1];
                }
            }
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                int bytes = buf.Length * 2;
                w.Write(0x46464952); w.Write(36 + bytes); w.Write(0x45564157); w.Write(0x20746D66);
                w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(0x61746164); w.Write(bytes);
                byte[] raw = new byte[bytes]; Buffer.BlockCopy(buf, 0, raw, 0, bytes); w.Write(raw);
            }
            return true;
        }
    }

    static class ProcessLoopback
    {
        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICompletion { void ActivateCompleted(IOperation op); }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IOperation { void GetActivateResult([MarshalAs(UnmanagedType.Error)] out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object iface); }

        [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAgileObject { }

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, IntPtr parms, ICompletion handler, out IOperation op);

        class Handler : ICompletion, IAgileObject
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public void ActivateCompleted(IOperation op) { try { Done.Set(); } catch { } }
        }

        static int build = -1;
        public static bool Supported
        {
            get
            {
                if (build < 0)
                {
                    build = 0;
                    try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) int.TryParse((k.GetValue("CurrentBuildNumber") ?? "0").ToString(), out build); } catch { }
                }
                return build >= 20348;
            }
        }

        public static IAudioClient Activate(int pid, bool exclude)
        {
            IntPtr p = Marshal.AllocHGlobal(12), pv = Marshal.AllocHGlobal(24);
            Handler h = new Handler();
            try
            {
                Marshal.WriteInt32(p, 0, 1); Marshal.WriteInt32(p, 4, pid); Marshal.WriteInt32(p, 8, exclude ? 1 : 0);
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                Marshal.WriteInt16(pv, 0, 65); Marshal.WriteInt32(pv, 8, 12); Marshal.WriteIntPtr(pv, 16, p);
                IOperation op;
                ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID, pv, h, out op);
                if (!h.Done.WaitOne(5000)) throw new Exception("Game audio didn't start in time");
                int hr; object o; op.GetActivateResult(out hr, out o);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                Marshal.ReleaseComObject(op);
                return (IAudioClient)o;
            }
            finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(pv); h.Done.Close(); }
        }
    }
}
