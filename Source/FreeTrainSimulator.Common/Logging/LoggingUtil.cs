using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

using FreeTrainSimulator.Common.Info;

namespace FreeTrainSimulator.Common.Logging
{
    public static partial class LoggingUtil
    {
        [GeneratedRegex(@"\{(\w*?)\}")]
        private static partial Regex paramReplacement();

        public static readonly string SeparatorLine = new string('-', 80);

        public const string BugTrackerUrl = "https://github.com/perpetualKid/FreeTrainSimulator/issues";

        public static string CustomizeLogFileName(string fileNameTemplate)
        {
            Dictionary<string, string> replacementValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "application", RuntimeInfo.ProductApplication },
                { "product", RuntimeInfo.ProductName },
                { "version", VersionInfo.Version},
                { "date", DateTime.Now.Date.ToString("d", CultureInfo.CurrentCulture) },
                { "time", TimeSpan.FromSeconds((int)DateTime.Now.TimeOfDay.TotalSeconds).ToString("t", CultureInfo.CurrentCulture) },
            };

            string result = paramReplacement().Replace(fileNameTemplate, delegate (Match match)
            {
                string key = match.Groups[1].Value;
                return replacementValues[key];
            });

            Regex invalidCharReplacement = new Regex(string.Format(CultureInfo.CurrentCulture, "[{0}]", Regex.Escape(new string(Path.GetInvalidFileNameChars()))));
            return invalidCharReplacement.Replace(result, "_");
        }

    }
}
