using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>An owned map of immutable snapshot values, in the original dictionary enumeration order.</summary>
    public sealed class SaveStateMap<T> : IReadOnlyDictionary<int, T>
    {
        private readonly Dictionary<int, T> entries;

        private SaveStateMap(Dictionary<int, T> entries)
        {
            this.entries = entries;
        }

        public int Count => entries.Count;
        public IEnumerable<int> Keys => entries.Keys;
        public IEnumerable<T> Values => entries.Values;
        public T this[int key] => entries[key];

        public bool ContainsKey(int key) => entries.ContainsKey(key);
        public bool TryGetValue(int key, out T value) => entries.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<int, T>> GetEnumerator() => entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public static SaveStateMap<T> Capture(Dictionary<int, T> source) =>
            Capture(source, value => value);

        public static SaveStateMap<T> Capture<TSource>(Dictionary<int, TSource> source, System.Func<TSource, T> freeze) =>
            source == null ? null : new SaveStateMap<T>(source.ToDictionary(entry => entry.Key, entry => freeze(entry.Value), source.Comparer));

        public Dictionary<int, T> ToDictionary() => ToDictionary(value => value);

        public Dictionary<int, TResult> ToDictionary<TResult>(System.Func<T, TResult> restore) =>
            entries.ToDictionary(entry => entry.Key, entry => restore(entry.Value), entries.Comparer);
    }
}