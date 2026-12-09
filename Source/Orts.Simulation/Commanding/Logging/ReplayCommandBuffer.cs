using System;
using System.Collections;
using System.Collections.Generic;

namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>Pending replay entries in dispatch order, excluding the consumed prefix.</summary>
    public sealed class ReplayCommandBuffer : IReadOnlyList<IReplayEntry>
    {
        private readonly List<IReplayEntry> entries = new List<IReplayEntry>();
        private int head;
        private int version;

        public int Count => entries.Count - head;

        public IReplayEntry this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfNegative(index);
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
                return entries[head + index];
            }
        }

        public void Add(IReplayEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entries.Add(entry);
            version++;
        }

        public void Clear()
        {
            entries.Clear();
            head = 0;
            version++;
        }

        internal void Advance()
        {
            entries[head++] = null;
            version++;
            if (head >= Count)
            {
                // Shift only when the live suffix is no larger than the consumed prefix.
                entries.RemoveRange(0, head);
                head = 0;
            }
        }

        public IEnumerator<IReplayEntry> GetEnumerator() => Enumerate(head, version);

        private IEnumerator<IReplayEntry> Enumerate(int index, int expectedVersion)
        {
            while (true)
            {
                if (version != expectedVersion)
                    throw new InvalidOperationException("Replay entries changed during enumeration.");
                if (index == entries.Count)
                    yield break;
                yield return entries[index++];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}