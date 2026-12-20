using FreeTrainSimulator.Common.Input;

using Microsoft.Xna.Framework;

namespace Orts.ActivityRunner.Viewer3D.RollingStock.CabView
{
    public interface ICabViewMouseControlRenderer
    {
        bool IsMouseWithin(Point mousePoint);
        void HandleUserInput(GenericButtonEventType buttonEventType, Point position, Vector2 delta);
        string GetControlName(Point mousePoint);
    }
}