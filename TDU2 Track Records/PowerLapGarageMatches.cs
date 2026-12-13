using System.Collections.Generic;

namespace TDU2_Track_Records
{
    internal sealed class GarageProfileCandidate
    {
        internal string ProfileKey { get; set; }
        internal string ProfileName { get; set; }
        public string Label { get; set; }
    }

    internal sealed class GarageLapMatch
    {
        internal Lap Lap { get; set; }
        internal List<GarageProfileCandidate> Candidates { get; set; }
        public string Label => $"{Lap.carName} · {Lap.LapTime}";
        public string ReviewLabel => $"{Label} · {Lap.Profile}";
    }
}
