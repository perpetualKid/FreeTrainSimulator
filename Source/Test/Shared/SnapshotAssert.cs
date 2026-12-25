using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Base;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests
{
    /// <summary>Compares persisted values, not the incidental padding MemoryPack copies from unmanaged values.</summary>
    internal static class SnapshotAssert
    {
        internal static void AreEquivalent<T>(T expected, T actual) => Compare(expected, actual, typeof(T).Name);

        private static void Compare(object expected, object actual, string path)
        {
            if (ReferenceEquals(expected, actual))
                return;
            if (expected == null || actual == null)
            {
                Assert.AreEqual(expected, actual, path);
                return;
            }
            Type type = expected.GetType();
            Assert.AreEqual(type, actual.GetType(), path);

            // Invalid path fixtures contain NaN. Compare components with float.Equals, not Vector3.operator ==.
            if (expected is WorldLocation location)
            {
                WorldLocation other = (WorldLocation)actual;
                Assert.AreEqual(location.Tile, other.Tile, $"{path}.Tile");
                Assert.AreEqual((location.Location.X, location.Location.Y, location.Location.Z),
                    (other.Location.X, other.Location.Y, other.Location.Z), $"{path}.Location");
                return;
            }

            if (expected is IEnumerable items && expected is not string)
            {
                // A default ImmutableArray cannot be enumerated and is distinct from an empty one.
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
                {
                    PropertyInfo isDefault = type.GetProperty(nameof(ImmutableArray<int>.IsDefault));
                    bool missing = (bool)isDefault.GetValue(expected);
                    Assert.AreEqual(missing, (bool)isDefault.GetValue(actual), $"{path}.IsDefault");
                    if (missing)
                        return;
                }
                if (expected is Array array)
                {
                    for (int dimension = 0; dimension < array.Rank; dimension++)
                        Assert.AreEqual(array.GetLength(dimension), ((Array)actual).GetLength(dimension), $"{path} dimension {dimension}");
                }
                object[] left = items.Cast<object>().ToArray();
                object[] right = ((IEnumerable)actual).Cast<object>().ToArray();
                Assert.AreEqual(left.Length, right.Length, $"{path}.Count");
                for (int i = 0; i < left.Length; i++)
                    Compare(left[i], right[i], $"{path}[{i}]");
                return;
            }

            if (!type.IsDefined(typeof(MemoryPackableAttribute)) && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)))
            {
                Assert.AreEqual(expected, actual, path);
                return;
            }

            // Some immutable snapshots expose their maps and matrices through private wire projections.
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (PropertyInfo property in type.GetProperties(members))
            {
                if (property.GetMethod == null || property.GetIndexParameters().Length != 0 || property.GetCustomAttribute<MemoryPackIgnoreAttribute>(true) != null)
                    continue;
                // Covariant overrides of ModelBase.Parent need not repeat the base property's ignore attribute.
                if (expected is ModelBase && property.Name == nameof(ModelBase.Parent))
                    continue;
                if (property.GetMethod.IsPublic || property.IsDefined(typeof(MemoryPackIncludeAttribute)))
                    Compare(property.GetValue(expected), property.GetValue(actual), $"{path}.{property.Name}");
            }
            foreach (FieldInfo field in type.GetFields(members))
            {
                if ((field.IsPublic || field.IsDefined(typeof(MemoryPackIncludeAttribute))) && !field.IsDefined(typeof(MemoryPackIgnoreAttribute)))
                    Compare(field.GetValue(expected), field.GetValue(actual), $"{path}.{field.Name}");
            }
        }
    }
}