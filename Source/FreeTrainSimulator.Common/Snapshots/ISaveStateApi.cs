using System.Threading.Tasks;

namespace FreeTrainSimulator.Common.Snapshots
{
    public interface ISaveStateApi<T> where T : class
    {
        public ValueTask<T> Snapshot();
        public ValueTask Restore(T saveState);
    }
}