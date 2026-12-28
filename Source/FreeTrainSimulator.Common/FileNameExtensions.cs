using System.IO;

namespace FreeTrainSimulator.Common
{
    public static class FileNameExtensions
    {
        /// <summary>
        /// Game save state
        /// </summary>
        public const string SaveFile = ".save";
        /// <summary>
        /// The file extension used for save-pack files.
        /// </summary>
        public const string SavePackFile = ".savepack";
        /// <summary>
        /// The file extension used for replay files.
        /// </summary>
        public const string ReplayFile = ".replay";
        /// <summary>
        /// The file name extension for timeline files.
        /// </summary>
        public const string TimelineFile = ".timeline";
        /// <summary>
        /// The file-name extension for journal replay files.
        /// </summary>
        public const string JournalReplayFile = ".journalreplay";
        /// <summary>
        /// Clear text reports
        /// </summary>
        public const string TextReport = ".txt";
        /// <summary>
        /// Clear text logs
        /// </summary>
        public const string LogFile = ".log";
        /// <summary>
        /// (Binary) data files, such as cached data
        /// </summary>
        public const string DataFile = ".dat";
        /// <summary>
        /// Compiled Shader File
        /// </summary>
        public const string CompiledShaderFile = ".mgfx";
        /// <summary>
        /// The file extension for PNG image files.
        /// </summary>
        public const string ImageFile = ".png";

        /// <summary>Checks that a filename component is not blank, has no invalid filename characters, and does not end in a dot or space.</summary>
        public static bool ValidateFileNameComponent(this string name) => !string.IsNullOrWhiteSpace(name) && !name.EndsWith('.') && !name.EndsWith(' ') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}
