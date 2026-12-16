using System;
using System.Collections.Immutable;

namespace Orts.ActivityRunner
{
    /// <summary>The validated input to the activity loader, independent of command-line parsing and profile selection.</summary>
    internal abstract record ActivityLaunchRequest
    {
        private ActivityLaunchRequest()
        {
        }

        internal enum JournalMode
        {
            Recover,
            Continue,
            ReplayLocalCheckpoint,
            ReplayPortableCheckpoint,
            ReplayFromPreviousSave,
        }

        internal sealed record Gameplay : ActivityLaunchRequest
        {
            /// <summary>Legacy gameplay tokens, or an empty array to use the profile's saved selections.</summary>
            internal ImmutableArray<string> Arguments { get; }

            /// <summary>Requests journal-only recording for a fresh single-player Explore run.</summary>
            internal bool JournalOnlyExplore { get; }
            internal bool ActivityRecovery { get; }

            internal Gameplay(ImmutableArray<string> arguments, bool journalOnlyExplore)
                : this(arguments, journalOnlyExplore, false)
            {
            }

            internal Gameplay(ImmutableArray<string> arguments, bool journalOnlyExplore, bool activityRecovery)
            {
                if (arguments.IsDefault)
                    throw new ArgumentException("Supply gameplay arguments or an empty array.", nameof(arguments));
                Arguments = arguments;
                JournalOnlyExplore = journalOnlyExplore;
                ActivityRecovery = activityRecovery;
            }
        }

        internal sealed record Journal : ActivityLaunchRequest
        {
            /// <summary>The requested recovery or checkpoint replay operation.</summary>
            internal JournalMode Mode { get; }

            /// <summary>The session folder for recovery, or the selected save path for replay.</summary>
            internal string Path { get; }
            internal bool PlayFromOrigin { get; init; }

            internal Journal(JournalMode mode, string path)
            {
                if (!Enum.IsDefined(mode))
                    throw new ArgumentOutOfRangeException(nameof(mode));
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
                Mode = mode;
                Path = path;
            }
        }
    }
}