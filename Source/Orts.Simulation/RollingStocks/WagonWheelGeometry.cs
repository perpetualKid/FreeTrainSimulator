using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;

namespace Orts.Simulation.RollingStocks
{
    internal sealed class WagonWheelGeometry
    {
        private readonly ConcurrentDictionary<string, Action<TrainCar>> placements = new(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] animationSubtreePrefixes =
        [
            "WIPER", "DOOR", "PANTO", "MIRROR", "UNLOADINGPARTS", "ORTSBELL",
            "ORTSITEM1CONTINUOUS", "ORTSITEM2CONTINUOUS", "ORTSITEM1TWOSTATE", "ORTSITEM2TWOSTATE",
        ];

        internal void Initialize(MSTSWagon wagon)
        {
            if (wagon.Parts.Count == 0 && wagon.WheelAxles.Count == 0 && !string.IsNullOrEmpty(wagon.MainShapeFileName))
            {
                string path = ShapeFile.ResolveWagonShapePath(wagon.WagFilePath, wagon.MainShapeFileName);
                Action<TrainCar> place = placements.GetOrAdd(path, ReadPlacement);
                place?.Invoke(wagon);
            }
            wagon.SetUpWheels();
        }

        private static Action<TrainCar> ReadPlacement(string path)
        {
            try
            {
                Shape shape = new ShapeFile(path, false).Shape;
                if (shape.LodControls.Count == 0 || shape.LodControls[0].DistanceLevels.Count == 0)
                    throw new InvalidDataException("Missing primary shape distance level.");
                DistanceLevel level = shape.LodControls[0].DistanceLevels[0];
                // The Viewer uses the first subobject and skips primitives without indices.
                if (level.SubObjects.Count == 0 || !level.SubObjects[0].Primitives.Any(primitive => primitive.IndexedTriList.VertexIndices.Count > 0))
                    return null;
                return ReadPlacement(shape.Matrices, level.DistanceLevelHeader.Hierarchy);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or SBRException or STFException or FormatException or OverflowException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
            {
                Trace.TraceWarning("Could not load wheel placement from '{0}': {1}", path, error.Message);
                return null;
            }
        }

        private static Action<TrainCar> ReadPlacement(Matrices matrices, int[] hierarchy)
        {
            if (hierarchy.Length == 0)
                return null;
            if (hierarchy.Length > matrices.Count)
                throw new InvalidDataException("Wheel placement hierarchy is longer than the matrix list.");

            float[] offsets = new float[hierarchy.Length];
            float[] heights = new float[hierarchy.Length];
            List<int>[] children = new List<int>[hierarchy.Length];
            for (int i = 0; i < hierarchy.Length; i++)
            {
                int parent = hierarchy[i];
                if (parent < -1 || parent >= hierarchy.Length)
                    throw new InvalidDataException("Invalid wheel placement matrix parent.");
                if (parent >= 0)
                    (children[parent] ??= new List<int>()).Add(i);
            }
            for (int i = 0; i < hierarchy.Length; i++)
            {
                Matrix product = Matrix.Identity;
                int depth = 0;
                for (int node = i; node >= 0; node = hierarchy[node])
                {
                    if (++depth > hierarchy.Length)
                        throw new InvalidDataException("Cyclic wheel placement matrix hierarchy.");
                    Matrix matrix = matrices[node];
                    if (node == 0 && hierarchy[0] == -1)
                        matrix.Translation = Vector3.Zero;
                    product *= matrix;
                }
                offsets[i] = product.M43;
                heights[i] = product.M42;
                if (!float.IsFinite(offsets[i]) || !float.IsFinite(heights[i]))
                    throw new InvalidDataException("Non-finite wheel placement matrix.");
            }

            int bogie1 = 0, bogie2 = 0, bogies1 = 0, bogies2 = 0, axles1 = 0, axles2 = 0;
            for (int i = 0; i < hierarchy.Length; i++)
            {
                string name = matrices.MatrixNames[i];
                if (name.Equals("BOGIE1", StringComparison.OrdinalIgnoreCase))
                {
                    bogie1 = i;
                    bogies1++;
                }
                else if (name.Equals("BOGIE2", StringComparison.OrdinalIgnoreCase))
                {
                    bogie2 = i;
                    bogies2++;
                }
                else if (name.Equals("BOGIE", StringComparison.OrdinalIgnoreCase))
                    bogie1 = i;

                if (name.Length == 8 && ShapeFile.IsWheelMatrix(name) && name[6] is '1' or '2')
                {
                    if (hierarchy[i] == bogie1 && name[7] is '1' or '2' or '3')
                        axles1++;
                    // Preserve the legacy second-bogie count (WHEELS21 is counted twice).
                    if (hierarchy[i] == bogie2)
                        axles2 += (name[6], name[7]) switch
                        {
                            ('2', '1') => 2,
                            ('1', '1' or '2' or '3') or ('2', '3') => 1,
                            _ => 0,
                        };
                }
            }

            List<Action<TrainCar>> operations = new();
            Stack<(int Matrix, int Bogie)> nodes = new();
            for (int i = hierarchy.Length - 1; i >= 0; i--)
                if (hierarchy[i] == -1)
                    nodes.Push((i, 0));
            while (nodes.TryPop(out (int Matrix, int Bogie) node))
            {
                int index = node.Matrix;
                string name = matrices.MatrixNames[index];
                if (ShapeFile.IsWheelMatrix(name))
                {
                    if (heights[index] < 3)
                    {
                        if (name.Length == 8 && node.Bogie == 0 && hierarchy[index] == 0)
                            name = name[..7];
                        int id = 0;
                        if (name.Length > 7)
                            int.TryParse(name.AsSpan(6, 1), out id);
                        operations.Add(car => car.AddWheelSet(offsets[index], id, hierarchy[index], name, axles1, axles2));
                    }
                    continue;
                }

                int bogie = 0;
                if (ShapeFile.IsBogieMatrix(name))
                {
                    int id = 1;
                    if (name.Length == 6)
                        int.TryParse(name.AsSpan(5), out id);
                    operations.Add(car => car.AddBogie(offsets[index], index, id, name, bogies1, bogies2));
                    bogie = index;
                }
                else if (Array.Exists(animationSubtreePrefixes, prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    continue;
                List<int> descendants = children[index];
                if (descendants != null)
                    for (int i = descendants.Count - 1; i >= 0; i--)
                        nodes.Push((descendants[i], bogie));
            }

            return car =>
            {
                foreach (Action<TrainCar> place in operations)
                    place(car);
            };
        }

    }
}