using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

using FreeTrainSimulator.Models.SaveState;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Compares the two independently decoded, same-version simulator states at a pinned handoff.</summary>
    internal static class JournalHandoffSnapshot
    {
        private static readonly ConcurrentDictionary<Type, FieldInfo[]> snapshotFields = new();
        private static readonly EqualityComparer<object> elementComparer = EqualityComparer<object>.Create(SameValue);

        internal static bool Matches(SimulatorSaveState starting, SimulatorSaveState retained) =>
            starting != null && retained != null && SameValue(starting, retained);

        private static bool SameValue(object left, object right)
        {
            if (ReferenceEquals(left, right))
                return true;
            if (left == null || right == null || left.GetType() != right.GetType())
                return false;

            Type type = left.GetType();
            if (left is float single)
                return BitConverter.SingleToInt32Bits(single) == BitConverter.SingleToInt32Bits((float)right);
            if (left is double number)
                return BitConverter.DoubleToInt64Bits(number) == BitConverter.DoubleToInt64Bits((double)right);
            if (type.IsPrimitive || type.IsEnum || left is string)
                return left.Equals(right);

            if (left is Array array)
            {
                for (int dimension = 0; dimension < array.Rank; dimension++)
                {
                    if (array.GetLength(dimension) != ((Array)right).GetLength(dimension))
                        return false;
                }
            }
            if (left is IEnumerable sequence)
            {
                // A default immutable array cannot be enumerated and is distinct from an empty array.
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
                {
                    PropertyInfo isDefault = type.GetProperty(nameof(ImmutableArray<int>.IsDefault));
                    bool missing = (bool)isDefault.GetValue(left);
                    bool otherMissing = (bool)isDefault.GetValue(right);
                    if (missing || otherMissing)
                        return missing == otherMissing;
                }
                return sequence.Cast<object>().SequenceEqual(((IEnumerable)right).Cast<object>(), elementComparer);
            }

            // Walk stored fields of the acyclic DTOs, not computed wire projections. This includes
            // private matrix cells and tuple fields, but never unmanaged padding or absent nullable data.
            FieldInfo[] fields = snapshotFields.GetOrAdd(type, static stateType =>
            {
                List<FieldInfo> members = new List<FieldInfo>();
                for (Type current = stateType; current != null; current = current.BaseType)
                    members.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
                return members.ToArray();
            });
            foreach (FieldInfo field in fields)
            {
                if (!SameValue(field.GetValue(left), field.GetValue(right)))
                    return false;
            }
            return fields.Length != 0;
        }
    }
}