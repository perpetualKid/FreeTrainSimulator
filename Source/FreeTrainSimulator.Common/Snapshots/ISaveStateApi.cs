using System.Threading.Tasks;

namespace FreeTrainSimulator.Common.Snapshots
{
    public interface ISaveStateApi<T> where T : class
    {
        ValueTask<T> Snapshot();
        ValueTask Restore(T saveState);
    }
}