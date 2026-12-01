// Audio checks for the Godot sample's staging runs, through Windows Core Audio (no extra packages).
//   audio-probe devices
//       Lists active endpoints and which one is the default for each role (console, multimedia, communications).
//       WebRTC's Windows audio device opens the default *communications* microphone and speakers.
//   audio-probe loopback --seconds=20 --freq=523.25 [--out=result.json] [--role=communications|console]
//       Records what an output device actually plays (WASAPI loopback) and measures, per second, the level and how
//       much of it is a tone at --freq (Goertzel). This proves a remote voice was played, not just received.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            var mode = args.Length > 0 ? args[0] : "devices";
            var options = args.Skip(1).Where(a => a.StartsWith("--")).Select(a => a.Substring(2).Split('=', 2))
                .ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "true");
            return mode switch
            {
                "devices" => Devices(),
                "loopback" => Loopback(options),
                "set-default-input" => SetDefaultInput(options),
                _ => Usage(),
            };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("audio-probe devices | loopback --seconds=20 --freq=523.25 [--out=file.json] [--role=communications]\n" +
            "            | set-default-input --name=<part of the name>|--id=<endpoint id> [--role=communications|console]");
        return 2;
    }

    private static int Devices()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        var lines = new List<string>();
        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            var defaults = new Dictionary<string, List<string>>();
            foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
            {
                if (enumerator.GetDefaultAudioEndpoint(flow, role, out var device) == 0)
                {
                    device.GetId(out var id);
                    if (!defaults.TryGetValue(id, out var roles))
                    {
                        defaults[id] = roles = new List<string>();
                    }

                    roles.Add(role.ToString().Substring(1).ToLowerInvariant());
                }
            }

            enumerator.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out var collection);
            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                device.GetId(out var id);
                var name = FriendlyName(device);
                lines.Add($"{(flow == EDataFlow.eRender ? "output" : "input "),-6} {name}" +
                          (defaults.TryGetValue(id, out var roles) ? "  [default: " + string.Join(", ", roles) + "]" : string.Empty));
            }
        }

        foreach (var line in lines)
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    // Changes a system setting: Windows' default microphone for one role. Prints the previous and the new default as JSON,
    // so the caller can put the previous one back with --id.
    private static int SetDefaultInput(Dictionary<string, string> options)
    {
        var role = options.GetValueOrDefault("role", "communications") == "console" ? ERole.eConsole : ERole.eCommunications;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        string previousId = null, previousName = null;
        if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, role, out var current) == 0)
        {
            current.GetId(out previousId);
            previousName = FriendlyName(current);
        }

        string targetId = options.GetValueOrDefault("id"), targetName = null;
        var wanted = options.GetValueOrDefault("name");
        enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE_ACTIVE, out var collection);
        collection.GetCount(out var count);
        for (uint i = 0; i < count; i++)
        {
            collection.Item(i, out var device);
            device.GetId(out var id);
            var name = FriendlyName(device);
            if ((targetId != null && id == targetId) ||
                (targetId == null && wanted != null && name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                targetId = id;
                targetName = name;
                break;
            }
        }

        if (targetName == null)
        {
            Console.Error.WriteLine("No active input matches " + (wanted ?? targetId));
            return 3;
        }

        var policy = (IPolicyConfig)new PolicyConfigClientComObject();
        Check(policy.SetDefaultEndpoint(targetId, role), "set default input");
        enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, role, out var after);
        after.GetId(out var afterId);
        Console.WriteLine("{\"role\":\"" + (role == ERole.eConsole ? "console" : "communications") + "\",\"previous\":{\"id\":" + Quote(previousId) +
                          ",\"name\":" + Quote(previousName) + "},\"now\":{\"id\":" + Quote(afterId) + ",\"name\":" + Quote(FriendlyName(after)) +
                          "},\"changed\":" + (afterId == targetId ? "true" : "false") + "}");
        return afterId == targetId ? 0 : 4;
    }

    private static int Loopback(Dictionary<string, string> options)
    {
        var seconds = double.Parse(options.GetValueOrDefault("seconds", "20"), CultureInfo.InvariantCulture);
        var freq = double.Parse(options.GetValueOrDefault("freq", "523.25"), CultureInfo.InvariantCulture);
        var role = options.GetValueOrDefault("role", "communications") == "console" ? ERole.eConsole : ERole.eCommunications;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        Check(enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, role, out var device), "default output");
        var deviceName = FriendlyName(device);
        var iid = typeof(IAudioClient).GUID;
        Check(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var clientObject), "activate");
        var client = (IAudioClient)clientObject;
        Check(client.GetMixFormat(out var formatPointer), "mix format");
        var format = Marshal.PtrToStructure<WAVEFORMATEX>(formatPointer);
        var isFloat = format.wFormatTag == 3 || (format.wFormatTag == 0xFFFE && format.wBitsPerSample == 32);
        Check(client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 10_000_000, 0, formatPointer, IntPtr.Zero), "initialize");
        var captureIid = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref captureIid, out var captureObject), "capture client");
        var capture = (IAudioCaptureClient)captureObject;

        var rate = (int)format.nSamplesPerSec;
        var channels = format.nChannels;
        var perSecond = new List<(double rms, double toneShare, int samples)>();
        var mono = new List<float>(rate);
        void FlushSecond()
        {
            var block = mono.ToArray();
            mono.Clear();
            var energy = block.Sum(s => (double)s * s);
            var rms = block.Length == 0 ? 0 : Math.Sqrt(energy / block.Length);
            // Goertzel power at freq, as a share of total power: near 1 for a clean tone, near 0 for anything else.
            var omega = 2 * Math.PI * freq / rate;
            double s1 = 0, s2 = 0, coeff = 2 * Math.Cos(omega);
            foreach (var x in block)
            {
                var s0 = x + coeff * s1 - s2;
                s2 = s1;
                s1 = s0;
            }

            var tonePower = s1 * s1 + s2 * s2 - coeff * s1 * s2;
            var share = energy <= 1e-12 ? 0 : Math.Min(1, 2 * tonePower / (block.Length * energy));
            perSecond.Add((rms, share, block.Length));
        }

        Check(client.Start(), "start");
        var started = DateTime.UtcNow;
        var lastSecond = 0;
        while ((DateTime.UtcNow - started).TotalSeconds < seconds)
        {
            Thread.Sleep(10);
            while (capture.GetNextPacketSize(out var packet) == 0 && packet > 0)
            {
                Check(capture.GetBuffer(out var data, out var frames, out var flags, out _, out _), "buffer");
                var silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                for (var f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (var c = 0; c < channels; c++)
                    {
                        if (!silent)
                        {
                            var offset = (f * channels + c) * (format.wBitsPerSample / 8);
                            sum += isFloat
                                ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, offset))
                                : Marshal.ReadInt16(data, offset) / 32768f;
                        }
                    }

                    mono.Add(sum / channels);
                }

                capture.ReleaseBuffer(frames);
            }

            // Loopback delivers nothing while nothing plays; count those seconds as silence.
            var second = (int)(DateTime.UtcNow - started).TotalSeconds;
            while (lastSecond < second)
            {
                lastSecond++;
                FlushSecond();
            }
        }

        client.Stop();
        var toneSeconds = perSecond.Count(s => s.rms > 0.0005 && s.toneShare > 0.5);
        var json = new StringBuilder();
        json.Append("{\"device\":").Append(Quote(deviceName)).Append(",\"role\":\"").Append(role == ERole.eConsole ? "console" : "communications")
            .Append("\",\"sampleRate\":").Append(rate).Append(",\"freq\":").Append(freq.ToString(CultureInfo.InvariantCulture))
            .Append(",\"seconds\":").Append(perSecond.Count).Append(",\"toneSeconds\":").Append(toneSeconds)
            .Append(",\"perSecond\":[")
            .Append(string.Join(",", perSecond.Select(s => string.Format(CultureInfo.InvariantCulture,
                "{{\"rms\":{0:0.000000},\"toneShare\":{1:0.000}}}", s.rms, s.toneShare))))
            .Append("]}");
        if (options.TryGetValue("out", out var outFile))
        {
            File.WriteAllText(outFile, json.ToString());
        }

        Console.WriteLine(json.ToString());
        return 0;
    }

    private static string Quote(string s) => "\"" + (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static void Check(int hr, string what)
    {
        if (hr != 0)
        {
            throw new InvalidOperationException($"{what} failed: 0x{hr:X8}");
        }
    }

    private static string FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0)
        {
            return "?";
        }

        var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
        if (store.GetValue(ref key, out var value) != 0)
        {
            return "?";
        }

        var name = value.vt == 31 ? Marshal.PtrToStringUni(value.pointerValue) : "?";
        return name;
    }

    // ---- Core Audio interop ----
    private const int DEVICE_STATE_ACTIVE = 1;
    private const int CLSCTX_ALL = 23;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const int AUDCLNT_BUFFERFLAGS_SILENT = 2;

    private enum EDataFlow { eRender, eCapture, eAll }

    private enum ERole { eConsole, eMultimedia, eCommunications }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public int pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr pointerValue;
        public IntPtr extra;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    // Undocumented but stable since Windows 7: the interface the Sound control panel uses to set default devices.
    // Only the slot order matters; the methods before SetDefaultEndpoint are never called.
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClientComObject
    {
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
        [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long qpcPosition);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }
}
