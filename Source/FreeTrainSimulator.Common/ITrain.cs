namespace FreeTrainSimulator.Common
{
    public interface ITrain
    {
        string Name { get; }
        int Number { get; }
        TrainType TrainType { get; }
    }
}