namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed record JournalFileExtent
    {
        public required string Path { get; init; }
        public required long Length { get; init; }
    }
}