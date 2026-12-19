namespace Orts.Simulation.Commanding.Journaling
{
    internal readonly record struct JournalPlaybackPosition
    {
        public long Offset { get; init; }
        public int Input { get; init; }
        public int Step { get; init; }
    }
}
