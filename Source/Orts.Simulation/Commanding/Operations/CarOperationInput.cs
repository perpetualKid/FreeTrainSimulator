using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class CarOperationInput : JournalInput
    {
        public CarOperationInput(double clockTime) : base(clockTime) { }

        public required CarOperationRequest Request { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true && SupportsOperation(Request.Operation);

        internal static bool SupportsOperation(CarOperation operation) => operation is CarOperation.Handbrake or CarOperation.FrontBrakeHose
            or CarOperation.FrontAngleCock or CarOperation.RearAngleCock or CarOperation.BleedOffValve or CarOperation.MultipleUnitConnection;
    }
}