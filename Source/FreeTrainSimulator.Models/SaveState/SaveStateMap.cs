using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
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

    // Keep the original dictionary enumeration order and distinguish a missing map from an empty one.
    public static class SaveStateMap
    {
        public static ImmutableArray<KeyValuePair<int, TValue>> Freeze<TValue>(Dictionary<int, TValue> source) =>
            source == null ? default : source.ToImmutableArray();

        public static ImmutableArray<KeyValuePair<int, TResult>> Freeze<TValue, TResult>(Dictionary<int, TValue> source, Func<TValue, TResult> freezeValue) =>
            source == null ? default : source.Select(entry => KeyValuePair.Create(entry.Key, freezeValue(entry.Value))).ToImmutableArray();

        public static Dictionary<int, TValue> Thaw<TValue>(ImmutableArray<KeyValuePair<int, TValue>> entries) =>
            entries.IsDefault ? null : new Dictionary<int, TValue>(entries);

        public static Dictionary<int, TResult> Thaw<TValue, TResult>(ImmutableArray<KeyValuePair<int, TValue>> entries, Func<TValue, TResult> thawValue) =>
            entries.IsDefault ? null : entries.ToDictionary(entry => entry.Key, entry => thawValue(entry.Value));

        public static ImmutableArray<KeyValuePair<int, ImmutableArray<T>>> FreezeCollections<T>(Dictionary<int, Collection<T>> source) =>
            Freeze(source, static items => items == null ? default : items.ToImmutableArray());

        public static Dictionary<int, Collection<T>> ThawCollections<T>(ImmutableArray<KeyValuePair<int, ImmutableArray<T>>> entries) =>
            Thaw(entries, static items => items.IsDefault ? null : new Collection<T>(items.ToArray()));

        public static ImmutableArray<KeyValuePair<int, ImmutableArray<ImmutableArray<KeyValuePair<int, int>>>>> FreezeDeadlocks(Dictionary<int, List<Dictionary<int, int>>> source) =>
            Freeze(source, static items => items == null ? default : items.Select(Freeze).ToImmutableArray());

        public static Dictionary<int, List<Dictionary<int, int>>> ThawDeadlocks(ImmutableArray<KeyValuePair<int, ImmutableArray<ImmutableArray<KeyValuePair<int, int>>>>> entries) =>
            Thaw(entries, static items => items.IsDefault ? null : items.Select(Thaw).ToList());
    }
}
