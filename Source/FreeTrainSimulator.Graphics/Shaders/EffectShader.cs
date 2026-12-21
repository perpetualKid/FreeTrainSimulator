using System;
using System.IO;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FreeTrainSimulator.Graphics.Shaders
{
    public abstract partial class EffectShader : Effect
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Error while loading effect shader '{FilePath}'.")]
        private static partial void LogEffectLoadFailure(ILogger logger, string filePath, Exception exception);

        private readonly byte worldIndex = byte.MaxValue;
        private readonly byte wvpIndex = byte.MaxValue;

#pragma warning disable CA1044 // Properties should not be write only
        public Matrix World
        {
            set => Parameters[worldIndex].SetValue(value);
        }

        public Matrix WorldViewProjection
        {
            set => Parameters[wvpIndex].SetValue(value);
        }
#pragma warning restore CA1044 // Properties should not be write only

        protected EffectShader(GraphicsDevice graphicsDevice, string shaderName) :
            base(graphicsDevice, GetEffectCode(shaderName + "Shader"))
        {
            for (byte i = 0; i < Parameters.Count; i++)
            {
                if (Parameters[i].Name.Equals("World", StringComparison.OrdinalIgnoreCase))
                    worldIndex = i;
                if (Parameters[i].Name.Equals("WorldViewProjection", StringComparison.OrdinalIgnoreCase))
                    wvpIndex = i;
            }
        }

        public virtual void SetState() { }

        public virtual void ResetState() { }


        private static byte[] GetEffectCode(string fileName)
        {
            try
            {
                string filePath = Path.Combine(RuntimeInfo.ContentFolder, fileName + ".mgfx");
                return File.ReadAllBytes(filePath);
            }
            catch (Exception exception)
            {
                LogEffectLoadFailure(ApplicationSession.GetLogger(typeof(EffectShader)), fileName, exception);
                throw;
            }
        }

    }
}
