using System;
using System.IO;

using Orts.Formats.Msts;

namespace Orts.Simulation
{
    /// <summary>Resolves native asset references from a standalone imported snapshot against its destination.</summary>
    internal sealed class ImportedSaveAssets
    {
        private static readonly char[] separators = new[] { '\\', '/' };
        private readonly FolderStructure.ContentFolder.RouteFolder route;

        public ImportedSaveAssets(FolderStructure.ContentFolder.RouteFolder route)
        {
            this.route = route;
        }

        public string ResolveStock(string savedPath)
        {
            string[] parts = ReadAbsolutePath(savedPath);
            if (parts.Length >= 4 && Is(parts[^4], "TRAINS") && ValidName(parts[^2]) && ValidName(parts[^1]))
            {
                string extension = Path.GetExtension(parts[^1]);
                if (Is(parts[^3], "TRAINSET") && (Is(extension, ".eng") || Is(extension, ".wag")))
                    return RequireFile(Path.Combine(route.ContentFolder.TrainSetsFolder, parts[^2], parts[^1]));
                if (Is(parts[^3], "ORTS_EOT") && Is(extension, ".eot"))
                    return RequireFile(Path.Combine(route.ContentFolder.EndOfTrainDevicesFolder, parts[^2], parts[^1]));
            }
            throw new InvalidDataException("The imported stock path does not match a supported MSTS stock layout.");
        }

        public string ResolveWeather(string savedPath)
        {
            string[] parts = ReadAbsolutePath(savedPath);
            if (parts.Length < 4 || !Is(parts[^4], "ROUTES") || !Is(parts[^3], route.RouteName)
                || !Is(parts[^2], "WeatherFiles") || !ValidName(parts[^1]) || !Is(Path.GetExtension(parts[^1]), ".weather-or"))
                throw new InvalidDataException("The imported weather path does not match the selected route's weather folder.");
            return RequireFile(Path.Combine(route.WeatherFolder, parts[^1]));
        }

        public string ResolveContainerLoad(string savedPath)
        {
            string[] parts = ReadAbsolutePath(savedPath);
            if (parts.Length < 4 || !Is(parts[^4], "TRAINS") || !Is(parts[^3], "TRAINSET")
                || !ValidName(parts[^2]) || !ValidName(parts[^1]) || !Is(Path.GetExtension(parts[^1]), ".load-or"))
                throw new InvalidDataException("The imported container load path does not match the MSTS trainset layout.");
            return RequireFile(Path.Combine(route.ContentFolder.TrainSetsFolder, parts[^2], parts[^1]));
        }

        public (string BaseFolder, string ShapeName) ResolveContainerShape(string savedBaseFolder, string savedShapeName)
        {
            string[] parts = ReadAbsolutePath(savedBaseFolder?.TrimEnd(separators));
            string[] shape = savedShapeName?.Split(separators);
            // Container snapshots store a trainset folder plus a shape relative to that folder's parent.
            if (parts.Length < 3 || !Is(parts[^3], "TRAINS") || !Is(parts[^2], "TRAINSET") || !ValidName(parts[^1])
                || shape == null || shape.Length < 3 || shape[0] != "..")
                throw new InvalidDataException("The imported container shape path does not match the MSTS trainset layout.");
            for (int i = 1; i < shape.Length; i++)
            {
                if (!ValidName(shape[i]))
                    throw new InvalidDataException("The imported container shape contains an invalid path component.");
            }
            string folder = Path.Combine(route.ContentFolder.TrainSetsFolder, parts[^1]);
            string shapeName = Path.Combine(shape);
            _ = RequireFile(Path.Combine(folder, shapeName));
            return (folder + Path.DirectorySeparatorChar, shapeName);
        }

        private static string[] ReadAbsolutePath(string path) => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)
            ? path.Split(separators)
            : throw new InvalidDataException("The imported asset is not an absolute path.");

        private static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && !name.EndsWith('.') && !name.EndsWith(' ')
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static bool Is(string value, string expected) => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

        private static string RequireFile(string path) => File.Exists(path) ? path : throw new FileNotFoundException("An asset required by the imported save is missing from the destination.", path);
    }
}
