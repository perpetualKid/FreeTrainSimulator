using System;
using System.Globalization;

namespace FreeTrainSimulator.Common.Logging
{
    public static class SessionFolderName
    {
        private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss'Z'";
        private const int TimestampLength = 20;

        internal static string Create(Guid id) => FormattableString.Invariant($"{DateTime.UtcNow.ToString(TimestampFormat, CultureInfo.InvariantCulture)}_{id:N}");

        public static bool TryGetSessionId(string name, out Guid id)
        {
            id = Guid.Empty;
            return name != null && name.Length == TimestampLength + 1 + 32 && name[TimestampLength] == '_'
                && DateTime.TryParseExact(name.AsSpan(0, TimestampLength), TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && Guid.TryParseExact(name.AsSpan(TimestampLength + 1), "N", out id) && id != Guid.Empty;
        }
    }
}