#nullable disable
// Audio capture, telemetry, keyboard input and transcript parsing from the original dashboard.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using D = System.Drawing;
using DI = System.Drawing.Imaging;

namespace DeckNative
{
    /// <summary>Keyboard chords and window focus.</summary>
    public static class Input
    {
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);

        static uint Flags(int vk) { return (vk >= 33 && vk <= 46) || vk == 0x5B ? 1u : 0u; }   // extended keys

        public static void Chord(int[] modifiers, int key)
        {
            foreach (int m in modifiers) keybd_event((byte)m, 0, Flags(m), UIntPtr.Zero);
            keybd_event((byte)key, 0, Flags(key), UIntPtr.Zero);
            keybd_event((byte)key, 0, Flags(key) | 2, UIntPtr.Zero);
            for (int i = modifiers.Length - 1; i >= 0; i--) keybd_event((byte)modifiers[i], 0, Flags(modifiers[i]) | 2, UIntPtr.Zero);
        }

        public static bool Focus(IntPtr window)
        {
            if (IsIconic(window)) ShowWindow(window, 9);
            // A background process may only take the foreground right after input; an Alt tap counts.
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            bool ok = SetForegroundWindow(window);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            return ok;
        }
    }

    // Both audio consumers must use the same COM interface types for each IID.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        int OpenPropertyStore();
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    /// <summary>Mute state of the default microphone.</summary>
    public static class Mic
    {
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(); int UnregisterControlChangeNotify(); int GetChannelCount();
            int SetMasterVolumeLevel(); int SetMasterVolumeLevelScalar(); int GetMasterVolumeLevel(); int GetMasterVolumeLevelScalar();
            int SetChannelVolumeLevel(); int SetChannelVolumeLevelScalar(); int GetChannelVolumeLevel(); int GetChannelVolumeLevelScalar();
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static IAudioEndpointVolume Endpoint()
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device;
            if (enumerator.GetDefaultAudioEndpoint(1, 0, out device) != 0 || device == null) return null;   // 1 = capture, 0 = console
            var iid = typeof(IAudioEndpointVolume).GUID;
            object instance;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out instance) != 0) return null;
            return (IAudioEndpointVolume)instance;
        }

        /// <summary>1 = muted, 0 = live, -1 = no microphone.</summary>
        public static int State()
        {
            try { var e = Endpoint(); if (e == null) return -1; bool muted; return e.GetMute(out muted) == 0 ? (muted ? 1 : 0) : -1; }
            catch { return -1; }
        }

        static readonly object gate = new object();
        static bool ReadMute(IAudioEndpointVolume endpoint)
        {
            Marshal.ThrowExceptionForHR(endpoint.GetMute(out bool muted));
            return muted;
        }

        static void SetMute(IAudioEndpointVolume endpoint, bool target)
        {
            var context = Guid.Empty;
            Marshal.ThrowExceptionForHR(endpoint.SetMute(target, ref context));
            if (ReadMute(endpoint) != target)
                throw new InvalidOperationException("Windows did not apply the microphone mute change.");
        }

        public static void Toggle()
        {
            lock (gate)
            {
                var endpoint = Endpoint() ?? throw new InvalidOperationException("Default microphone unavailable.");
                SetMute(endpoint, !ReadMute(endpoint));
            }
        }
    }

    public static class SysInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint Length, MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        static long _idle, _total;

        public static int MemoryPercent()
        {
            var status = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref status) ? (int)status.MemoryLoad : 0;
        }

        /// <summary>CPU use since the previous call.</summary>
        public static int CpuPercent()
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            long total = kernel + user, dIdle = idle - _idle, dTotal = total - _total;
            _idle = idle; _total = total;
            return dTotal <= 0 ? 0 : (int)Math.Max(0, Math.Min(100, 100 - 100 * dIdle / dTotal));
        }

        // NVML ships with the NVIDIA driver (System32\nvml.dll); asking it directly avoids starting nvidia-smi every few seconds.
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);

        static IntPtr _gpu;
        static int _gpuState;   // 0 = not tried yet, 1 = ready, -1 = no NVIDIA GPU or driver

        /// <summary>Temperature of the first NVIDIA GPU in °C, or -1 when there is none.</summary>
        public static int GpuTemp()
        {
            try
            {
                if (_gpuState == 0) _gpuState = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _gpu) == 0 ? 1 : -1;
                uint celsius;
                return _gpuState == 1 && nvmlDeviceGetTemperature(_gpu, 0, out celsius) == 0 ? (int)celsius : -1;
            }
            catch { _gpuState = -1; return -1; }
        }
    }

    /// <summary>
    /// Live spectrum of whatever the PC is playing: a WASAPI loopback capture of the default
    /// output device, analysed on a background thread into log-spaced bands from 0 to 1.
    /// </summary>
    public static class Spectrum
    {
        [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            int GetBufferSize(); int GetStreamLatency(); int GetCurrentPadding(); int IsFormatSupported();
            [PreserveSig] int GetMixFormat(out IntPtr format);
            int GetDevicePeriod();
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            int Reset(); int SetEventHandle();
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }

        const int FftSize = 4096, Bands = 48;
        const double LowHz = 40, HighHz = 16000;
        const float RangeDb = 40;          // height of the display, in dB below the loudest recent band
        const float QuietestCeilingDb = -50;   // anything quieter than this is treated as silence, not amplified
        const float TiltDbPerOctave = 1.5f;    // lifts the treble, which carries far less energy than the bass
        const float FallPerSecond = 1.7f, PeakHoldSeconds = 0.35f, PeakFallPerSecond = 0.7f;

        static readonly object Gate = new object();
        static readonly float[] _level = new float[Bands], _peak = new float[Bands], _hold = new float[Bands];
        static readonly float[] _ring = new float[FftSize], _re = new float[FftSize], _im = new float[FftSize];
        static readonly float[] _window = new float[FftSize], _cos = new float[FftSize / 2], _sin = new float[FftSize / 2];
        static readonly double[] _db = new double[Bands];
        static float[] _floats = new float[0];
        static short[] _shorts = new short[0];
        static int _ringPos;
        static float _ceilingDb = QuietestCeilingDb;
        static Thread _thread;
        static volatile bool _active;

        /// <summary>True while any bar is above zero, so the caller knows there is something to animate.</summary>
        public static bool Active { get { return _active; } }
        /// <summary>Why the capture last stopped, or empty while it is healthy.</summary>
        public static volatile string LastError = "";

        public static void Start()
        {
            lock (Gate)
            {
                if (_thread != null) return;
                for (int i = 0; i < FftSize; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1)));
                for (int i = 0; i < FftSize / 2; i++) { _cos[i] = (float)Math.Cos(2 * Math.PI * i / FftSize); _sin[i] = (float)Math.Sin(2 * Math.PI * i / FftSize); }
                _thread = new Thread(Run) { IsBackground = true, Name = "deck-spectrum" };
                _thread.Start();
            }
        }

        /// <summary>Returns 2 x bars values from 0 to 1: the bar heights, then their peak markers.</summary>
        public static float[] Read(int bars)
        {
            bars = Math.Max(1, Math.Min(Bands, bars));
            var result = new float[2 * bars];
            lock (Gate)
            {
                for (int b = 0; b < Bands; b++)
                {
                    int bar = b * bars / Bands;
                    if (_level[b] > result[bar]) result[bar] = _level[b];
                    if (_peak[b] > result[bars + bar]) result[bars + bar] = _peak[b];
                }
            }
            return result;
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        static void Run()
        {
            while (true)
            {
                try { Capture(); LastError = ""; }
                catch (Exception e) { LastError = e.Message; }
                // The device went away or changed: let the bars fall, then try the new default.
                for (int i = 0; i < 40 && _active; i++) { Settle(0.02f); Thread.Sleep(20); }
                Thread.Sleep(1000);
            }
        }

        static string DefaultOutputId(IMMDeviceEnumerator enumerator, out IMMDevice device)
        {
            string id = null;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) { device = null; return null; }   // 0 = render, 1 = multimedia
            device.GetId(out id);
            return id;
        }

        static void Capture()
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device = null; IAudioClient client = null; IAudioCaptureClient capture = null;
            try
            {
                string id = DefaultOutputId(enumerator, out device);
                if (id == null) throw new InvalidOperationException("no audio output device");

                var iid = typeof(IAudioClient).GUID; object instance;
                Check(device.Activate(ref iid, 23, IntPtr.Zero, out instance));
                client = (IAudioClient)instance;

                IntPtr format; Check(client.GetMixFormat(out format));
                int channels, rate, bits; bool isFloat;
                try
                {
                    int tag = (ushort)Marshal.ReadInt16(format, 0);
                    channels = Marshal.ReadInt16(format, 2); rate = Marshal.ReadInt32(format, 4); bits = Marshal.ReadInt16(format, 14);
                    isFloat = tag == 3 || (tag == 0xFFFE && Marshal.ReadInt32(format, 24) == 3);   // 0xFFFE = extensible: the sub-format says float or PCM
                    Check(client.Initialize(0, 0x00020000, 2000000, 0, format, IntPtr.Zero));       // shared mode, loopback, 200 ms buffer
                }
                finally { Marshal.FreeCoTaskMem(format); }
                if (!(isFloat && bits == 32) && !(!isFloat && bits == 16)) throw new NotSupportedException("unsupported mix format (" + bits + " bit)");

                var cid = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref cid, out instance));
                capture = (IAudioCaptureClient)instance;
                Check(client.Start());

                var watch = System.Diagnostics.Stopwatch.StartNew();
                long lastAnalysis = 0, lastDeviceCheck = 0;
                bool heard = false;
                while (true)
                {
                    uint packet; Check(capture.GetNextPacketSize(out packet));
                    while (packet > 0)
                    {
                        IntPtr data; uint frames, flags; ulong position, qpc;
                        Check(capture.GetBuffer(out data, out frames, out flags, out position, out qpc));
                        Push(data, (int)frames, channels, isFloat, (flags & 2) != 0);   // 2 = the packet is silence
                        Check(capture.ReleaseBuffer(frames));
                        Check(capture.GetNextPacketSize(out packet));
                        heard = true;
                    }

                    long now = watch.ElapsedMilliseconds;
                    if (now - lastAnalysis >= 12)
                    {
                        float seconds = (now - lastAnalysis) / 1000f;
                        // Nothing playing means no packets at all, so feed silence for the time that passed.
                        if (!heard) PushSilence((int)(rate * seconds));
                        if (heard || _active) Analyse(seconds, rate);
                        lastAnalysis = now; heard = false;
                    }
                    if (now - lastDeviceCheck >= 2000)
                    {
                        lastDeviceCheck = now;
                        IMMDevice current; string currentId = DefaultOutputId(enumerator, out current);
                        if (current != null) Marshal.ReleaseComObject(current);
                        if (currentId != id) return;   // headphones plugged in, monitor switched...
                    }
                    Thread.Sleep(5);
                }
            }
            finally
            {
                try { if (client != null) client.Stop(); } catch { }
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (client != null) Marshal.ReleaseComObject(client);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        static void Push(IntPtr data, int frames, int channels, bool isFloat, bool silent)
        {
            if (silent || data == IntPtr.Zero) { PushSilence(frames); return; }
            int count = frames * channels, mix = Math.Min(channels, 2);
            if (isFloat)
            {
                if (_floats.Length < count) _floats = new float[count];
                Marshal.Copy(data, _floats, 0, count);
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (int c = 0; c < mix; c++) sum += _floats[f * channels + c];
                    _ring[_ringPos] = sum / mix; _ringPos = (_ringPos + 1) % FftSize;
                }
            }
            else
            {
                if (_shorts.Length < count) _shorts = new short[count];
                Marshal.Copy(data, _shorts, 0, count);
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (int c = 0; c < mix; c++) sum += _shorts[f * channels + c] / 32768f;
                    _ring[_ringPos] = sum / mix; _ringPos = (_ringPos + 1) % FftSize;
                }
            }
        }

        static void PushSilence(int frames)
        {
            for (int f = Math.Min(frames, FftSize); f > 0; f--) { _ring[_ringPos] = 0; _ringPos = (_ringPos + 1) % FftSize; }
        }

        static void Analyse(float seconds, int rate)
        {
            for (int i = 0; i < FftSize; i++) { _re[i] = _ring[(_ringPos + i) % FftSize] * _window[i]; _im[i] = 0; }
            Fft(_re, _im);

            // Power per band, in dB relative to a full-scale sine. Adding up the bins of each
            // log-spaced band makes ordinary music come out roughly level from bass to treble.
            double norm = (FftSize / 4.0) * (FftSize / 4.0), loudest = -200;
            double binsPerHz = (double)FftSize / rate;
            for (int b = 0; b < Bands; b++)
            {
                double lo = LowHz * Math.Pow(HighHz / LowHz, (double)b / Bands), hi = LowHz * Math.Pow(HighHz / LowHz, (double)(b + 1) / Bands);
                double centre = Math.Sqrt(lo * hi), power;
                if ((hi - lo) * binsPerHz < 1)
                {
                    // The lowest bands are narrower than one FFT bin: read between the two nearest bins.
                    double at = centre * binsPerHz; int k = (int)at; double t = at - k;
                    power = (1 - t) * (_re[k] * _re[k] + _im[k] * _im[k]) + t * (_re[k + 1] * _re[k + 1] + _im[k + 1] * _im[k + 1]);
                }
                else
                {
                    int first = (int)Math.Round(lo * binsPerHz), last = Math.Min(FftSize / 2, Math.Max(first + 1, (int)Math.Round(hi * binsPerHz)));
                    power = 0;
                    for (int k = first; k < last; k++) power += _re[k] * _re[k] + _im[k] * _im[k];
                }
                _db[b] = 10 * Math.Log10(power / norm + 1e-12) + TiltDbPerOctave * Math.Log(centre / 1000, 2);
                if (_db[b] > loudest) loudest = _db[b];
            }

            // Automatic gain: the top of the display follows the loudest recent band, so quiet
            // and loud playback both fill it. It eases back down by 2 dB a second.
            _ceilingDb = Math.Max(Math.Max(_ceilingDb - 2 * seconds, (float)loudest), QuietestCeilingDb);
            lock (Gate)
            {
                bool any = false;
                for (int b = 0; b < Bands; b++)
                {
                    float target = Math.Max(0, Math.Min(1, ((float)_db[b] - (_ceilingDb - RangeDb)) / RangeDb));
                    Move(b, target, seconds);
                    if (_level[b] > 0.005f || _peak[b] > 0.005f) any = true;
                }
                _active = any;
            }
        }

        /// <summary>Lets every bar fall with no new sound (used while the capture is being reopened).</summary>
        static void Settle(float seconds)
        {
            lock (Gate)
            {
                bool any = false;
                for (int b = 0; b < Bands; b++) { Move(b, 0, seconds); if (_level[b] > 0.005f || _peak[b] > 0.005f) any = true; }
                _active = any;
            }
        }

        // Bars jump up quickly and fall at a steady rate; each peak marker hangs for a moment, then drops.
        static void Move(int b, float target, float seconds)
        {
            _level[b] = target > _level[b] ? _level[b] + (target - _level[b]) * Math.Min(1, seconds * 65) : Math.Max(target, _level[b] - FallPerSecond * seconds);
            if (_level[b] >= _peak[b]) { _peak[b] = _level[b]; _hold[b] = PeakHoldSeconds; }
            else if ((_hold[b] -= seconds) <= 0) _peak[b] = Math.Max(_level[b], _peak[b] - PeakFallPerSecond * seconds);
        }

        static void Fft(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { float swap = re[i]; re[i] = re[j]; re[j] = swap; }   // im is all zero on entry
            }
            for (int length = 2; length <= n; length <<= 1)
            {
                int half = length >> 1, step = n / length;
                for (int start = 0; start < n; start += length)
                {
                    for (int k = 0; k < half; k++)
                    {
                        float wr = _cos[k * step], wi = -_sin[k * step];
                        int a = start + k, b = a + half;
                        float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Draws the spectrum as a mural of LED segments across a block of keys, 4 bars to a key.
    /// It lives here rather than in the script because it is redrawn many times a second.
    /// </summary>
    public static class Mural
    {
        // 12 segments to a key, 8 px apart. The strip of bezel between two rows of keys counts
        // as 3 hidden segments, so a bar reads as one column that passes behind the gap.
        public const int Segs = 12, GapSegs = 3;

        static readonly D.Color Background = D.Color.FromArgb(5, 6, 8), Unlit = D.Color.FromArgb(16, 22, 31);
        static readonly Dictionary<int, D.SolidBrush> _brushes = new Dictionary<int, D.SolidBrush>();

        static int Total(int rowCount) { return Segs * rowCount + GapSegs * (rowCount - 1); }
        static int Below(int row, int rowCount) { return (rowCount - 1 - row) * (Segs + GapSegs); }

        /// <summary>
        /// What one key shows, as 8 numbers: how many of its segments are lit in each of its 4
        /// bars, then which segment carries each bar's bright cap (-1 for none). 'levels' is
        /// Spectrum.Read output; 'column' and 'row' count from the mural's top-left key.
        /// </summary>
        public static int[] KeySegments(float[] levels, int column, int row, int rowCount)
        {
            int bars = levels.Length / 2, total = Total(rowCount), below = Below(row, rowCount);
            var segments = new int[8];
            for (int b = 0; b < 4; b++)
            {
                int lit = (int)Math.Round(levels[4 * column + b] * total);
                int cap = Math.Max(lit, (int)Math.Round(levels[bars + 4 * column + b] * total)) - 1 - below;
                segments[b] = Math.Max(0, Math.Min(Segs, lit - below));
                segments[4 + b] = cap >= 0 && cap < Segs ? cap : -1;
            }
            return segments;
        }

        static D.Color Hsv(double hue, double saturation, double value)
        {
            double c = value * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - c, r = 0, g = 0, b = 0;
            switch ((int)(hue / 60) % 6)
            {
                case 0: r = c; g = x; break;
                case 1: r = x; g = c; break;
                case 2: g = c; b = x; break;
                case 3: g = x; b = c; break;
                case 4: r = x; b = c; break;
                default: r = c; b = x; break;
            }
            return D.Color.FromArgb((int)Math.Round(255 * (r + m)), (int)Math.Round(255 * (g + m)), (int)Math.Round(255 * (b + m)));
        }

        static D.SolidBrush BrushFor(D.Color color)
        {
            D.SolidBrush brush;
            if (!_brushes.TryGetValue(color.ToArgb(), out brush)) { brush = new D.SolidBrush(color); _brushes[color.ToArgb()] = brush; }
            return brush;
        }

        /// <summary>The 96x96 picture of one key. 'firstBar' of 'bars' sets the colours; 'row' of 'rowCount' the shading.</summary>
        public static D.Bitmap RenderKey(int[] segments, int firstBar, int bars, int row, int rowCount)
        {
            int total = Total(rowCount), below = Below(row, rowCount);
            var bitmap = new D.Bitmap(96, 96, DI.PixelFormat.Format24bppRgb);
            using (var g = D.Graphics.FromImage(bitmap))
            {
                g.Clear(Background);
                for (int b = 0; b < 4; b++)
                {
                    // Bass is cyan and treble is pink, whatever the width of the mural; each bar
                    // deepens toward the bottom of the whole mural, not of the key.
                    double hue = 185 + 140.0 * (firstBar + b) / Math.Max(1, bars - 1);
                    for (int s = 0; s < Segs; s++)
                    {
                        D.Color color = Unlit;
                        if (s == segments[4 + b]) color = Hsv(hue, 0.22, 1);
                        else if (s < segments[b])
                        {
                            double height = (below + s + 0.5) / total;
                            color = Hsv(hue, 1 - 0.5 * height, 0.72 + 0.28 * height);
                        }
                        g.FillRectangle(BrushFor(color), 3 + 24 * b, 96 - 8 * (s + 1) + 1, 18, 6);
                    }
                }
            }
            return bitmap;
        }

    }
    /// <summary>Latest state of one session, read from the tail of its transcript.</summary>
    public sealed class TailInfo
    {
        public long Context;      // tokens in the context window at the last model call
        public string Model = "";
        public string Tool = "";  // tool the last assistant turn called, if any
        internal PromptKind Prompt;
        public DateTime LastReply;
    }

    /// <summary>
    /// Adds up today's token use across all Claude Code transcripts, reading only what was
    /// appended since the previous scan. Token counts only; message text is never kept.
    /// </summary>
    public sealed class UsageScanner
    {
        sealed class Request { public int Hour; public long In, Out, CacheRead, CacheWrite; public string File; }

        static readonly Regex RxRequest = new Regex("\"requestId\":\"([^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex RxTime = new Regex("\"timestamp\":\"([^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex RxIn = new Regex("\"input_tokens\":(\\d+)", RegexOptions.Compiled);
        static readonly Regex RxOut = new Regex("\"output_tokens\":(\\d+)", RegexOptions.Compiled);
        static readonly Regex RxCacheRead = new Regex("\"cache_read_input_tokens\":(\\d+)", RegexOptions.Compiled);
        static readonly Regex RxCacheWrite = new Regex("\"cache_creation_input_tokens\":(\\d+)", RegexOptions.Compiled);
        static readonly Regex RxModel = new Regex("\"model\":\"([^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex RxTool = new Regex("\"type\":\"tool_use\",\"id\":\"[^\"]+\",\"name\":\"([^\"]+)\"", RegexOptions.Compiled);

        readonly Dictionary<string, long> _offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Request> _requests = new Dictionary<string, Request>();
        DateTime _day;

        public long In, Out, CacheRead, CacheWrite;
        public int Requests;
        public long[] HourOut = new long[24];

        static long First(Regex rx, string text, int from)
        {
            var m = rx.Match(text, from);
            return m.Success ? long.Parse(m.Groups[1].Value) : 0;
        }

        static bool IsModelTurn(string line, out int usageAt)
        {
            usageAt = -1;
            if (line.IndexOf("\"type\":\"assistant\"", StringComparison.Ordinal) < 0) return false;
            usageAt = line.IndexOf("\"usage\":{", StringComparison.Ordinal);
            return usageAt >= 0;
        }

        // Stream complete UTF-8 lines. Leave an unfinished write for the next poll and
        // avoid materializing an entire transcript in both UTF-8 and UTF-16.
        IEnumerable<string> CompleteTurns(string file, long offset)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = offset;
            using var pending = new MemoryStream();
            byte[] data = new byte[65536];
            int n;
            while ((n = stream.Read(data, 0, data.Length)) > 0)
            {
                int start = 0;
                while (start < n)
                {
                    int end = Array.IndexOf(data, (byte)'\n', start, n - start);
                    if (end < 0) { pending.Write(data, start, n - start); break; }
                    pending.Write(data, start, end - start);
                    _offsets[file] = stream.Position - n + end + 1;
                    var bytes = pending.GetBuffer();
                    int count = (int)pending.Length;
                    if (bytes.AsSpan(0, count).IndexOf("\"usage\":{"u8) >= 0)
                        yield return Encoding.UTF8.GetString(bytes, 0, count);
                    pending.SetLength(0);
                    start = end + 1;
                }
            }
        }

        public void Scan(string root)
        {
            var today = DateTime.Now.Date;
            if (today != _day) { _day = today; _offsets.Clear(); _requests.Clear(); }
            if (!Directory.Exists(root)) return;

            foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTime < today) continue;
                    long offset;
                    _offsets.TryGetValue(file, out offset);
                    if (info.Length < offset) offset = 0;
                    if (info.Length == offset) continue;

                    foreach (var line in CompleteTurns(file, offset))
                    {
                        int usageAt;
                        if (!IsModelTurn(line, out usageAt)) continue;
                        var time = RxTime.Match(line);
                        DateTime stamp;
                        if (!time.Success || !DateTime.TryParse(time.Groups[1].Value, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out stamp)) continue;
                        stamp = stamp.ToLocalTime();
                        if (stamp.Date != today) continue;

                        var id = RxRequest.Match(line);
                        string key = id.Success ? id.Groups[1].Value : file + "@" + time.Groups[1].Value;
                        Request request;
                        if (!_requests.TryGetValue(key, out request)) { request = new Request(); _requests[key] = request; }
                        // A streamed turn is written several times; later lines carry the final counts.
                        request.Hour = stamp.Hour;
                        request.File = file;
                        request.In = First(RxIn, line, usageAt);
                        request.Out = Math.Max(request.Out, First(RxOut, line, usageAt));
                        request.CacheRead = First(RxCacheRead, line, usageAt);
                        request.CacheWrite = First(RxCacheWrite, line, usageAt);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            In = Out = CacheRead = CacheWrite = 0;
            HourOut = new long[24];
            foreach (var r in _requests.Values)
            {
                In += r.In; Out += r.Out; CacheRead += r.CacheRead; CacheWrite += r.CacheWrite;
                HourOut[r.Hour] += r.Out;
            }
            Requests = _requests.Count;
        }

        /// <summary>Output tokens produced today by one transcript file.</summary>
        public long OutForFile(string file)
        {
            long total = 0;
            foreach (var r in _requests.Values) if (string.Equals(r.File, file, StringComparison.OrdinalIgnoreCase)) total += r.Out;
            return total;
        }

        /// <summary>Context size, model and last tool from the end of a transcript.</summary>
        public static TailInfo ReadTail(string file, int maxBytes)
        {
            var info = new TailInfo();
            try
            {
                byte[] data;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, stream.Length - maxBytes);
                    stream.Seek(start, SeekOrigin.Begin);
                    data = new byte[stream.Length - start];
                    int got = 0, n;
                    while (got < data.Length && (n = stream.Read(data, got, data.Length - got)) > 0) got += n;
                }
                var lines = Encoding.UTF8.GetString(data).Split('\n');
                info.Prompt = PromptDetection.ClaudeTail(lines, out info.LastReply);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    var line = lines[i];
                    int usageAt;
                    if (!IsModelTurn(line, out usageAt)) continue;
                    if (line.IndexOf("\"isSidechain\":true", StringComparison.Ordinal) >= 0) continue;   // sub-agent turn
                    info.Context = First(RxIn, line, usageAt) + First(RxCacheRead, line, usageAt) + First(RxCacheWrite, line, usageAt);
                    var model = RxModel.Match(line);
                    if (model.Success) info.Model = model.Groups[1].Value;
                    var tools = RxTool.Matches(line);
                    if (tools.Count > 0) info.Tool = tools[tools.Count - 1].Groups[1].Value;
                    break;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return info;
        }
    }
}
