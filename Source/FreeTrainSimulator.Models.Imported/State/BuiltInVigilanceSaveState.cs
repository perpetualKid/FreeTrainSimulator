using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record BuiltInVigilanceSaveState
    {
        /// <summary>The built-in vigilance monitor phase.</summary>
        public int Phase { get; init; }

        /// <summary>Signed seconds from game time to the alarm deadline, or null when stopped.</summary>
        public double? AlarmTimerOffset { get; init; }

        /// <summary>Signed seconds from game time to the emergency deadline, or null when stopped.</summary>
        public double? EmergencyTimerOffset { get; init; }

        /// <summary>Signed seconds from game time to the penalty deadline, or null when stopped.</summary>
        public double? PenaltyTimerOffset { get; init; }

        /// <summary>The last published warning display, independent of phase.</summary>
        public bool AlarmDisplay { get; init; }

        /// <summary>The last published emergency display, independent of phase.</summary>
        public bool EmergencyDisplay { get; init; }

        /// <summary>The last published audible alarm flag, independent of phase.</summary>
        public bool AlarmSound { get; init; }

        /// <summary>The last published penalty indicator.</summary>
        public bool? PenaltyApplication { get; init; }

        /// <summary>The last published TCS horn command.</summary>
        public bool? Horn { get; init; }

        /// <summary>The last published power authorization.</summary>
        public bool? PowerAuthorization { get; init; }

        /// <summary>The last published traction authorization.</summary>
        public bool? TractionAuthorization { get; init; }
    }
}