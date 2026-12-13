using System;
using System.Collections.Generic;
using System.Linq;

namespace TDU2_Track_Records
{
    internal sealed class LiveCheckpointCapture
    {
        internal sealed class Sample
        {
            internal int Gate { get; set; }
            internal int ElapsedMs { get; set; }
            internal DateTime ObservedUtc { get; set; }
        }

        private readonly Queue<List<Sample>> attempts = new Queue<List<Sample>>();
        private List<Sample> current;
        private Sample previous;

        internal void Reset()
        {
            attempts.Clear();
            current = null;
            previous = null;
        }

        internal void Add(Sample sample)
        {
            if (sample == null)
            {
                current = null;
                previous = null;
                return;
            }

            // The game updates the index and elapsed fields separately.
            if (previous?.ElapsedMs == sample.ElapsedMs)
                return;

            previous = sample;
            if (sample.Gate == 1)
            {
                current = new List<Sample> { sample };
                attempts.Enqueue(current);
                if (attempts.Count > 12)
                    attempts.Dequeue();
            }
            else if (current != null && sample.Gate == current.Count + 1 && sample.ElapsedMs > current.Last().ElapsedMs)
                current.Add(sample);
            else
                current = null;
        }

        internal Sample[][] Snapshot() => attempts.Select(run => run.ToArray()).ToArray();

        internal static long[] Match(IReadOnlyList<Sample[]> attempts, long? finishUnix, int expectedGates, double seconds)
        {
            if (attempts == null || !(finishUnix > 0) || finishUnix >= 253402300799L || expectedGates <= 0 || seconds <= 0)
                return null;

            DateTime finish = DateTimeOffset.FromUnixTimeSeconds(finishUnix.Value).UtcDateTime;
            // Allow for presentation of the result and serialization of T_Date to whole seconds.
            var matches = attempts.Where(run => run.Length == expectedGates &&
                Math.Abs((run.Last().ObservedUtc - finish).TotalSeconds) <= 4 &&
                Math.Abs(run.Last().ElapsedMs - seconds * 1000) <= 100).Take(2).ToList();
            return matches.Count == 1 ? matches[0].Select(sample => (long)sample.ElapsedMs).ToArray() : null;
        }
    }
}
