using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TDU2_Track_Records
{
    internal sealed class EventWeather
    {
        internal const int MixedRoad = 4;

        public double dry_seconds { get; set; }
        public double wet_seconds { get; set; }
        public DateTime start_utc { get; set; }
        public DateTime finish_utc { get; set; }

        internal int Road => dry_seconds > 0 && wet_seconds > 0
            ? MixedRoad : wet_seconds > 0 ? 1 : 0;

        internal int DryPercent => dry_seconds + wet_seconds > 0
            ? (int)Math.Round(dry_seconds * 100 / (dry_seconds + wet_seconds)) : 0;

        internal string RoadBreakdown => $"{DryPercent}% dry / {100 - DryPercent}% wet";

        internal string Label => Road == MixedRoad ? $"Mixed · {RoadBreakdown}" : SurfaceName(Road);

        internal static string SurfaceName(int? road)
        {
            switch (road)
            {
                case 0: return "Dry";
                case 1: return "Wet";
                case MixedRoad: return "Mixed";
                default: return "Dry (unverified)";
            }
        }

        internal static int? FinishRoadFromEvidence(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf("\"road_at_finish\"", StringComparison.Ordinal) < 0)
                return null;
            try
            {
                if (new JavaScriptSerializer().DeserializeObject(raw) is IDictionary<string, object> capture &&
                    capture.TryGetValue("road_at_finish", out var value) && value is int road && (road == 0 || road == 1))
                    return road;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        internal static EventWeather FromEvidence(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf("\"event_weather\"", StringComparison.Ordinal) < 0)
                return null;
            try
            {
                if (!(new JavaScriptSerializer().DeserializeObject(raw) is Dictionary<string, object> capture) ||
                    !capture.TryGetValue("event_weather", out object value) ||
                    !(value is Dictionary<string, object> surface) ||
                    !TryGetDuration(surface, "dry_seconds", out double dry) ||
                    !TryGetDuration(surface, "wet_seconds", out double wet) ||
                    dry + wet <= 0 || double.IsInfinity(dry + wet))
                    return null;

                return new EventWeather { dry_seconds = dry, wet_seconds = wet };
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static bool TryGetDuration(Dictionary<string, object> surface, string key, out double seconds)
        {
            surface.TryGetValue(key, out object value);
            return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out seconds) && seconds >= 0;
        }
    }

    internal sealed class LiveEventWeather
    {
        internal sealed class Sample
        {
            internal DateTime Utc;
            internal int Island, Clock, Segment;
            internal float Wetness, Water;
            internal bool Drying, Wet;
        }

        private Sample previous;
        private int segment;
        private readonly Queue<Sample> samples = new Queue<Sample>();

        internal void Reset()
        {
            samples.Clear();
            previous = null;
        }

        internal void Add(Sample sample)
        {
            if (sample == null)
            {
                if (previous != null)
                    segment++;
                previous = null;
                return;
            }
            // The Ibiza observations bracket the transition at about .28 wetting and .10 drying.
            sample.Segment = segment;
            bool continuous = Continuous(previous, sample);
            bool drying = continuous ? previous.Wet : sample.Drying;
            sample.Wet = sample.Water > 0 && (drying ? sample.Wetness > .10f : sample.Wetness >= .28f);
            samples.Enqueue(sample);
            previous = sample;
            while ((sample.Utc - samples.Peek().Utc).TotalHours > 4)
                samples.Dequeue();
        }

        private static bool Continuous(Sample a, Sample b) =>
            a != null && b != null && a.Segment == b.Segment && a.Island == b.Island && b.Utc > a.Utc &&
            (b.Utc - a.Utc).TotalSeconds <= 3.5 && (b.Clock - a.Clock + 86400) % 86400 <= 90;

        internal Sample[] Snapshot() => samples.ToArray();

        internal static EventWeather Summarize(IReadOnlyList<Sample> observations, long? finishUnix,
            DateTime saveUtc, double seconds, int island)
        {
            if (observations == null || observations.Count < 2 || seconds <= 0 ||
                double.IsNaN(seconds) || seconds >= TimeSpan.FromHours(4).TotalSeconds ||
                !TryGetFinish(finishUnix, saveUtc, out DateTime finish))
                return null;
            var start = finish.AddSeconds(-seconds);
            if (observations[0].Utc > start || observations[observations.Count - 1].Utc < finish)
                return null;

            var result = new EventWeather
            {
                start_utc = start, finish_utc = finish
            };
            for (int i = 1; i < observations.Count; i++)
            {
                Sample a = observations[i - 1], b = observations[i];
                if (b.Utc <= start)
                    continue;
                if (a.Utc >= finish)
                    break;
                if (!Continuous(a, b) || a.Island != island)
                    return null;
                var from = a.Utc > start ? a.Utc : start;
                var to = b.Utc < finish ? b.Utc : finish;
                double elapsed = (to - from).TotalSeconds;
                if (a.Wet)
                    result.wet_seconds += elapsed;
                else
                    result.dry_seconds += elapsed;
            }
            return result.dry_seconds + result.wet_seconds > 0 ? result : null;
        }

        internal static Sample AtFinish(IReadOnlyList<Sample> observations, long? finishUnix, DateTime saveUtc, int island)
        {
            if (observations == null || observations.Count < 2 || !TryGetFinish(finishUnix, saveUtc, out DateTime finish))
                return null;

            // Require one consistent surface across the entire second represented by T_Date.
            int index = observations.Count - 1;
            while (index >= 0 && observations[index].Utc > finish)
                index--;
            if (index < 0 || observations[index].Island != island)
                return null;
            var sample = observations[index];
            DateTime end = finish.AddSeconds(1);
            for (int i = index + 1; i < observations.Count; i++)
            {
                var next = observations[i];
                if (!Continuous(observations[i - 1], next) || next.Wet != sample.Wet)
                    return null;
                if (next.Utc >= end)
                    return sample;
            }
            return null;
        }

        private static bool TryGetFinish(long? finishUnix, DateTime saveUtc, out DateTime finish)
        {
            // T_Date is a whole-second attempt timestamp. DATA can be written later.
            finish = default;
            if (!finishUnix.HasValue || finishUnix.Value <= 0 || finishUnix.Value >= 253402300799L)
                return false;
            finish = DateTimeOffset.FromUnixTimeSeconds(finishUnix.Value).UtcDateTime;
            double lag = (saveUtc - finish).TotalSeconds;
            return lag >= -1 && lag <= 60;
        }
    }

    internal sealed class GameWeatherReader : IDisposable
    {
        private const string SupportedHash = "30457EECABFAD8B1DAAC95CD3B64C0DE0D0DF41F7B0B9AC315EABFF192486664";
        private const long PreferredBase = 0x400000;
        private SafeFileHandle handle;
        private long imageBase;
        private int? attemptedPid;
        internal string UnavailableReason { get; private set; }

        internal LiveEventWeather.Sample Read()
        {
            if (handle == null)
            {
                var matches = Process.GetProcessesByName("TestDrive2");
                try
                {
                    if (matches.Length != 1)
                    {
                        attemptedPid = null;
                        UnavailableReason = "Supported retail game process unavailable";
                        return null;
                    }
                    int pid = matches[0].Id;
                    if (attemptedPid == pid)
                        return null;
                    attemptedPid = pid;
                    Attach(pid);
                }
                catch (Exception error) when (error is IOException || error is Win32Exception ||
                    error is UnauthorizedAccessException || error is InvalidOperationException)
                {
                    Dispose();
                    UnavailableReason = error is Win32Exception accessError && accessError.NativeErrorCode == 5
                        ? "Run Track Records as administrator to read live data from the elevated game."
                        : error.Message;
                    return null;
                }
                finally
                {
                    foreach (var process in matches)
                        process.Dispose();
                }
            }

            var state = ReadBytes(imageBase + 0x0117A028 - PreferredBase, 0xB40);
            var world = ReadBytes(imageBase + 0x00FE5028 - PreferredBase, 4);
            if (state == null || world == null)
            {
                Dispose();
                UnavailableReason = "Game road surface readings unavailable";
                return null;
            }
            UnavailableReason = null;
            int island = BitConverter.ToInt32(world, 0);
            int forecast = BitConverter.ToInt32(state, 0xB30);
            float hour = BitConverter.ToSingle(state, 0x4E4);
            float minute = BitConverter.ToSingle(state, 0x4E8);
            float second = BitConverter.ToSingle(state, 0x4EC);
            float? rain = null, wet = null, water = null;
            uint activeType = BitConverter.ToUInt32(state, 0x2F8);
            uint entries = BitConverter.ToUInt32(state, 0x380);
            if (island < 0 || island > 1 || forecast < 0 || forecast > 5 || activeType > 5 ||
                entries < 0x10000 || entries >= 0xFFFFFF00 ||
                !(hour >= 0 && hour < 24 && minute >= 0 && minute < 60 && second >= 0 && second < 60))
                return null;
            var bounds = ReadBytes(entries + activeType * 0x44L + 0x30, 8);
            if (bounds == null)
                return null;
            uint begin = BitConverter.ToUInt32(bounds, 0), end = BitConverter.ToUInt32(bounds, 4);
            long size = (long)end - begin;
            if (begin < 0x10000 || size <= 0 || size > 512 * 0x38 || size % 0x38 != 0)
                return null;
            var data = ReadBytes(begin, (int)size);
            if (data == null)
                return null;
            for (int offset = 0; offset < data.Length; offset += 0x38)
            {
                if (BitConverter.ToUInt32(data, offset + 0x28) != 1)
                    continue;
                float value = BitConverter.ToSingle(data, offset + 0x18);
                if (float.IsNaN(value) || float.IsInfinity(value))
                    continue;
                switch (BitConverter.ToUInt64(data, offset))
                {
                    case 0x504C415F4E49829A: rain = value; break;
                    case 0x4FA68CB6AD8D8FA7: wet = value; break;
                    case 0xDFE6E7F44F40243B: water = value; break;
                }
            }
            if (!wet.HasValue || !water.HasValue)
                return null;
            return new LiveEventWeather.Sample
            {
                Utc = DateTime.UtcNow, Island = island, Drying = forecast == 4 && rain <= .001f,
                Wetness = wet.Value, Water = water.Value,
                Clock = (int)(hour * 3600 + minute * 60 + second)
            };
        }

        internal LiveCheckpointCapture.Sample ReadCheckpoint()
        {
            if (handle == null)
                return null;

            // On the supported retail executable the local driver is the first
            // timing row in the race participant manager. The game writes the
            // checkpoint index and elapsed milliseconds into that row.
            const long participantManager = 0x01197EC0;
            var timing = ReadBytes(imageBase + participantManager - PreferredBase, 0x3C);
            if (timing == null ||
                BitConverter.ToUInt32(timing, 0) != imageBase + 0x00F08E68 - PreferredBase ||
                BitConverter.ToInt32(timing, 0x10) < 1)
                return null;

            int gate = BitConverter.ToInt32(timing, 0x34);
            int elapsed = BitConverter.ToInt32(timing, 0x38);
            if (gate < 1 || gate > 512 || elapsed <= 0)
                return null;

            return new LiveCheckpointCapture.Sample { Gate = gate, ElapsedMs = elapsed, ObservedUtc = DateTime.UtcNow };
        }

        private void Attach(int pid)
        {
            handle = OpenProcess(0x1010, false, pid);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open TDU2 for read-only road surface access");
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            if (!QueryFullProcessImageName(handle, 0, path, ref length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Game executable path unavailable");
            using (var file = File.OpenRead(path.ToString()))
            using (var sha = SHA256.Create())
            {
                if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != SupportedHash)
                    throw new InvalidOperationException("Automatic road surface detection is unavailable for this game build");
            }
            using (var snapshot = CreateToolhelp32Snapshot(0x18, pid))
            {
                var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf(typeof(ModuleEntry)) };
                if (snapshot.IsInvalid || !Module32First(snapshot, ref entry) ||
                    !string.Equals(entry.Path, path.ToString(), StringComparison.OrdinalIgnoreCase))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Game module unavailable");
                imageBase = IntPtr.Size == 4 ? (uint)entry.Base.ToInt32() : entry.Base.ToInt64();
            }
        }

        private byte[] ReadBytes(long address, int length)
        {
            var buffer = new byte[length];
            var pointer = IntPtr.Size == 4 ? new IntPtr(unchecked((int)address)) : new IntPtr(address);
            return ReadProcessMemory(handle, pointer, buffer, new UIntPtr((uint)length), out UIntPtr read) &&
                read.ToUInt64() == (ulong)length ? buffer : null;
        }

        public void Dispose()
        {
            handle?.Dispose();
            handle = null;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ModuleEntry
        {
            internal uint Size, ModuleId, ProcessId, GlobalUsage, ProcessUsage;
            internal IntPtr Base;
            internal uint ModuleSize;
            internal IntPtr Module;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int processId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, int processId);
        [DllImport("kernel32.dll", EntryPoint = "Module32FirstW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Module32First(SafeFileHandle snapshot, ref ModuleEntry module);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(SafeFileHandle process, IntPtr address, [Out] byte[] buffer,
            UIntPtr length, out UIntPtr read);
    }
}
