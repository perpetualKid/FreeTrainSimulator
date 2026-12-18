using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class CabSwitchInput : JournalInput
    {
        public CabSwitchInput(double clockTime) : base(clockTime) { }

        public required CabSwitchAction Action { get; init; }

        /// <summary>Ordered car identities and orientations for a train-wide authored command.</summary>
        public string ConsistFingerprint { get; init; }

        public override bool PayloadValid() => true;
    }
}