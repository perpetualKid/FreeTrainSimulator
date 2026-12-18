using System.Collections.Generic;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private bool recordsSlipperyTrackDraws;
        private double? slipperyTrackRecordingClock;
        private List<JournalSlipperyTrackDraw> recordedSlipperyTrackDraws;
        private readonly List<JournalSlipperyTrackDraw> stagedSlipperyTrackDraws = [];
        private int slipperyTrackDrawIndex;
        private SlipperyTrackReplayMode slipperyTrackReplayMode;

        /// <summary>Gets the route clock of the first supported redraw made during replay of a journal segment without draw capture.</summary>
        public double? JournalSlipperyTrackLimitationClock { get; private set; }

        private enum SlipperyTrackReplayMode
        {
            None,
            Legacy,
            Captured,
        }

        private bool SupportsSlipperyTrackDraws(MSTSLocomotive locomotive) => Simulator.ActivityType == ActivityType.Explorer
            && Simulator.ActivityRun == null && locomotive is MSTSDieselLocomotive && IsOriginalSinglePlayerLocomotive(locomotive)
            && ReferenceEquals(locomotive.Train, Simulator.OriginalPlayerTrain) && locomotive.Train.Cars.Count == 1;

        internal bool TryReplaySlipperyTrackDraw(MSTSLocomotive locomotive, SlipperyTrackDrawSite site, out float lengthM, out float distanceM)
        {
            lengthM = distanceM = 0;
            if (slipperyTrackReplayMode == SlipperyTrackReplayMode.None || !SupportsSlipperyTrackDraws(locomotive))
                return false;
            if (slipperyTrackReplayMode == SlipperyTrackReplayMode.Legacy)
            {
                JournalSlipperyTrackLimitationClock ??= Simulator.ClockTime;
                return false;
            }
            if (slipperyTrackDrawIndex >= stagedSlipperyTrackDraws.Count)
                throw new InvalidDataException("Native update requested a missing slippery-track draw.");
            JournalSlipperyTrackDraw draw = stagedSlipperyTrackDraws[slipperyTrackDrawIndex++];
            if (draw.Site != site)
                throw new InvalidDataException("Native slippery-track draw does not match the recorded site.");
            lengthM = draw.LengthM;
            distanceM = draw.DistanceM;
            return true;
        }

        internal void CaptureSlipperyTrackDraw(MSTSLocomotive locomotive, SlipperyTrackDrawSite site, float lengthM, float distanceM)
        {
            if (slipperyTrackRecordingClock.HasValue && SupportsSlipperyTrackDraws(locomotive))
            {
                (recordedSlipperyTrackDraws ??= []).Add(new JournalSlipperyTrackDraw
                {
                    ClockTime = slipperyTrackRecordingClock.Value,
                    Site = site,
                    LengthM = lengthM,
                    DistanceM = distanceM,
                });
            }
        }

        private void ClearStagedSlipperyTrackDraws()
        {
            slipperyTrackReplayMode = SlipperyTrackReplayMode.None;
            stagedSlipperyTrackDraws.Clear();
            slipperyTrackDrawIndex = 0;
        }
    }
}