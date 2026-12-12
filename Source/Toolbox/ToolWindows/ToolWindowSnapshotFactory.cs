using System.Collections.Generic;
using System.Collections.Immutable;
using System.Drawing;

using FreeTrainSimulator.Common.DebugInfo;

namespace FreeTrainSimulator.Toolbox.ToolWindows
{
    /// <summary>
    /// Builds immutable <see cref="ToolWindowSnapshot"/> instances from MonoGame-side
    /// <see cref="INameValueInformationProvider"/> sources. Centralizes the conversion of the
    /// MonoGame-specific <see cref="FormatOption"/> colours/styles to BCL types so the hosted tool-window
    /// bridges (debug, track item, track node) share one implementation and the WPF shell never references
    /// MonoGame.
    /// </summary>
    internal static class ToolWindowSnapshotFactory
    {
        /// <summary>
        /// Builds a snapshot from one or more information providers. Null providers (and providers with a
        /// null <see cref="INameValueInformationProvider.DetailInfo"/>) are skipped. Must be called on the
        /// game thread because the providers are mutated there each frame.
        /// </summary>
        public static ToolWindowSnapshot FromProviders(IEnumerable<INameValueInformationProvider> providers)
        {
            ImmutableArray<ToolWindowRow>.Builder builder = ImmutableArray.CreateBuilder<ToolWindowRow>();

            if (providers is not null)
            {
                foreach (INameValueInformationProvider provider in providers)
                    AppendProvider(builder, provider);
            }

            return new ToolWindowSnapshot { Rows = builder.ToImmutable() };
        }

        /// <summary>
        /// Builds a snapshot from a single information provider. Convenience overload for the track
        /// item/node bridges that surface exactly one provider.
        /// </summary>
        public static ToolWindowSnapshot FromProvider(INameValueInformationProvider provider)
            => FromProvider(provider, ToolWindowSnapshot.Empty);

        /// <summary>Reuses the previous snapshot when the provider's ordered rows and formatting are unchanged.</summary>
        public static ToolWindowSnapshot FromProvider(INameValueInformationProvider provider, ToolWindowSnapshot previous)
        {
            InformationDictionary detail = provider?.DetailInfo;
            if (detail is null || detail.Count == 0)
                return ToolWindowSnapshot.Empty;

            Dictionary<string, FormatOption> formatting = provider.FormattingOptions;
            ICollection<string> keys = detail.Keys;
            ImmutableArray<ToolWindowRow>.Builder builder = keys.Count == previous.Rows.Length
                ? null : ImmutableArray.CreateBuilder<ToolWindowRow>(keys.Count);
            int index = 0;
            foreach (string key in keys)
            {
                ToolWindowRow row = ReadRow(key, detail, formatting);
                if (builder is null && row != previous.Rows[index])
                {
                    builder = ImmutableArray.CreateBuilder<ToolWindowRow>(keys.Count);
                    builder.AddRange(previous.Rows, index);
                }

                builder?.Add(row);
                index++;
            }

            return builder is null ? previous : new ToolWindowSnapshot { Rows = builder.MoveToImmutable() };
        }

        private static void AppendProvider(ImmutableArray<ToolWindowRow>.Builder builder, INameValueInformationProvider provider)
        {
            InformationDictionary detail = provider?.DetailInfo;
            if (detail is null)
                return;

            Dictionary<string, FormatOption> formatting = provider.FormattingOptions;
            foreach (string key in detail.Keys)
                builder.Add(ReadRow(key, detail, formatting));
        }

        private static ToolWindowRow ReadRow(string key, InformationDictionary detail, Dictionary<string, FormatOption> formatting)
        {
            FormatOption format = null;
            _ = formatting?.TryGetValue(key, out format);
            Microsoft.Xna.Framework.Color? textColor = format?.TextColor;
            Color? color = textColor.HasValue
                ? Color.FromArgb(textColor.Value.A, textColor.Value.R, textColor.Value.G, textColor.Value.B)
                : null;
            bool bold = format?.FontStyle.HasFlag(FontStyle.Bold) ?? false;
            return new ToolWindowRow { Name = key, Value = detail[key], Color = color, Bold = bold };
        }
    }
}
