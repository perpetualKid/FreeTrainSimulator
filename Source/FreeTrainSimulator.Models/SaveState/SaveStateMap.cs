using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>An owned map of immutable snapshot values, in the original dictionary enumeration order.</summary>
#pragma warning disable CA1710 // This snapshot map has no mutable dictionary API.
    public sealed class SaveStateMap<TKey, T> : IReadOnlyDictionary<TKey, T>
#pragma warning restore CA1710
    {
        private readonly Dictionary<TKey, T> entries;

        private SaveStateMap(Dictionary<TKey, T> entries)
        {
            this.entries = entries;
        }

        public int Count => entries.Count;
        public IEnumerable<TKey> Keys => entries.Keys;
        public IEnumerable<T> Values => entries.Values;
        public T this[TKey key] => entries[key];

        public bool ContainsKey(TKey key) => entries.ContainsKey(key);
        public bool TryGetValue(TKey key, out T value) => entries.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<TKey, T>> GetEnumerator() => entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

#pragma warning disable CA1000 // The destination snapshot type determines which projection Capture accepts.
        public static SaveStateMap<TKey, T> Capture(Dictionary<TKey, T> source) =>
            Capture(source, static value => value);

        public static SaveStateMap<TKey, T> Capture<TSource>(Dictionary<TKey, TSource> source, Func<TSource, T> freeze) =>
            source == null ? null : new SaveStateMap<TKey, T>(source.ToDictionary(entry => entry.Key, entry => freeze(entry.Value), source.Comparer));
#pragma warning restore CA1000

        public Dictionary<TKey, T> ToDictionary() => ToDictionary(value => value);

        public Dictionary<TKey, TResult> ToDictionary<TResult>(Func<T, TResult> restore) =>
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
