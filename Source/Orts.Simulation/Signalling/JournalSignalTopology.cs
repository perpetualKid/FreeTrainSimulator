using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Signalling;
using Orts.Simulation.Track;

namespace Orts.Simulation.Signalling
{
    internal static class JournalSignalTopology
    {
        internal static byte[] Capture(SignalEnvironment environment)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                Add(1);
                Add(TrackCircuitSection.TrackCircuitList.Count);
                foreach (TrackCircuitSection section in TrackCircuitSection.TrackCircuitList)
                {
                    Add(section.Index);
                    Add(section.OriginalIndex);
                    Add((int)section.CircuitType);
                    Add(BitConverter.SingleToInt32Bits(section.Length));
                    for (int direction = 0; direction < 2; direction++)
                    {
                        Add(section.EndSignals[(TrackDirection)direction]?.Index ?? -1);
                        for (int end = 0; end < 2; end++)
                        {
                            Add(section.Pins[(TrackDirection)direction, (SignalLocation)end].Link);
                            Add((int)section.Pins[(TrackDirection)direction, (SignalLocation)end].Direction);
                        }
                    }
                }

                Add(environment.Signals.Count);
                foreach (Signal signal in environment.Signals)
                {
                    Add(signal.Index);
                    Add(signal.TrackCircuitIndex);
                    Add(signal.TrackCircuitNextIndex);
                    Add((int)signal.TrackCircuitDirection);
                    Add((int)signal.TrackCircuitNextDirection);
                    Add(BitConverter.SingleToInt32Bits(signal.TrackCircuitOffset));
                    Add(signal.SignalHeads.Count);
                    foreach (SignalHead head in signal.SignalHeads)
                    {
                        Add(head.TDBIndex);
                        Add(head.TrackJunctionNode);
                        Add(head.JunctionPath);
                        Add(head.JunctionMainNode);
                        Add(head.SignalFunction.Index);
                        Add(head.NormalSubType.Index);
                        SignalType type = head.SignalType;
                        Add(type == null ? 0 : 1);
                        if (type == null)
                            continue;
                        AddString(type.Name);
                        Add((int)type.SignalFlags);
                        Add((int)type.SignalClearAheadMode);
                        Add(type.ClearAheadNumber);
                        Add(BitConverter.SingleToInt32Bits(type.ApproachControlLimitPosition ?? float.NaN));
                        Add(BitConverter.SingleToInt32Bits(type.ApproachControlLimitSpeed ?? float.NaN));
                        Add(type.SignalAspects.Length);
                        foreach (SignalAspect aspect in type.SignalAspects)
                        {
                            Add((int)aspect.Aspect);
                            Add((int)aspect.AspectFlags);
                            Add(BitConverter.SingleToInt32Bits(aspect.SpeedLimit));
                            Add(type.DrawStates.TryGetValue(aspect.DrawStateName ?? string.Empty, out SignalDrawState drawState) ? drawState.Index : -1);
                        }
                    }
                }
                return hash.GetHashAndReset();

                void Add(int value)
                {
                    Span<byte> bytes = stackalloc byte[sizeof(int)];
                    BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
                    hash.AppendData(bytes);
                }

                void AddString(string value)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
                    Add(bytes.Length);
                    hash.AppendData(bytes);
                }
            }
        }
    }
}