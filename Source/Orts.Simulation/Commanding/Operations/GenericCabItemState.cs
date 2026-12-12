using System;

using MemoryPack;

using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Requested state for one of the two generic locomotive cab switches.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class GenericCabItemState
    {
        /// <summary>Gets the switch to operate.</summary>
        public GenericCabItem Item { get; }

        /// <summary>Gets the requested switch state.</summary>
        public bool Enabled { get; }

        public GenericCabItemState(GenericCabItem item, bool enabled)
        {
            if (item is not (GenericCabItem.Item1 or GenericCabItem.Item2))
                throw new ArgumentOutOfRangeException(nameof(item));

            Item = item;
            Enabled = enabled;
        }
    }
}