using System;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Graphics.Xna
{
    public partial class TextureManager : ResourceGameComponent<Texture2D>
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Missing texture {FilePath} replaced with default texture.")]
        private static partial void LogDefaultTexture(ILogger logger, string filePath);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Required DDS texture {FilePath} does not exist; trying ACE texture instead.")]
        private static partial void LogDdsFallback(ILogger logger, string filePath);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Unsupported texture format: {FilePath}")]
        private static partial void LogUnsupportedTexture(ILogger logger, string filePath);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Texture file {FileName} not found or invalid data.")]
        private static partial void LogUnavailableTexture(ILogger logger, string fileName);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Skipped texture {FilePath}.")]
        private static partial void LogSkippedTexture(ILogger logger, string filePath, Exception exception);

        private bool resourcesDisposed;
        private ExceptionDispatchInfo releaseFailure;

        public Texture2D MissingTexture { get; private set; }

        public TextureManager(Game game) : base(game)
        {
            SweepInterval = 60;
            MissingTexture = LoadTexture(Path.Combine(RuntimeInfo.ContentFolder, "blank.png"), game);
        }

        protected override void Dispose(bool disposing)
        {
            if (!disposing)
            {
                base.Dispose(false);
                return;
            }
            if (resourcesDisposed)
            {
                releaseFailure?.Throw();
                return;
            }
            resourcesDisposed = true;

            try
            {
                Texture2D missingTexture = MissingTexture;
                MissingTexture = null;
                Exception failure = null;
                try
                {
                    base.Dispose(true);
                }
                catch (Exception error) when (CleanupExceptionPolicy.CanContinue(error))
                {
                    failure = error;
                }
                try
                {
                    missingTexture?.Dispose();
                }
                catch (Exception error) when (CleanupExceptionPolicy.CanContinue(error))
                {
                    failure = failure == null ? error : new AggregateException(failure, error);
                }
                if (failure != null)
                {
                    releaseFailure = ExceptionDispatchInfo.Capture(failure);
                    releaseFailure.Throw();
                }
            }
            catch (Exception error)
            {
                releaseFailure = ExceptionDispatchInfo.Capture(error);
                throw;
            }
        }

        public Texture2D GetTextureCached(string path)
        {
            return GetTextureCached(path, MissingTexture);
        }

        /// <summary>
        /// returns a texture loaded from given path.
        /// The texture may have been loaded before, and returned from cache instead.
        /// If DDS texture are preferred per user settings, a DDS texture will be returned if found over an given ACE texture.
        /// If DDS is not found, and ACE texture may be returned (or vice versa).
        /// </summary>
        public Texture2D GetTextureCached(string path, Texture2D defaultTexture)
        {
            if (string.IsNullOrEmpty(path))
                return defaultTexture;

            int identifier = string.GetHashCode(path, StringComparison.OrdinalIgnoreCase);
            Texture2D texture = Get(identifier, () => LoadTexture(path, Game));
            if (texture == null)
            {
                LogDefaultTexture(ApplicationSession.GetLogger(typeof(TextureManager)), path);
                texture = defaultTexture;
            }
            return texture;
        }

        /// <summary>
        /// Tries to load a texture from path, but does not add to resource cache.
        /// Calling component holds a reference to the retrieved texture.
        /// Should be used for components permanently holding a texture, or do not need to reuse and manage lifecycle themselves.
        /// </summary>
        public static Texture2D GetTextureStatic(string path, Game game, bool cache = false)
        {
            TextureManager instance = game?.Components.OfType<TextureManager>().FirstOrDefault()
#pragma warning disable CA2000 // Dispose objects before losing scope
                ?? new TextureManager(game);
#pragma warning restore CA2000 // Dispose objects before losing scope
            return string.IsNullOrEmpty(path) ? instance.MissingTexture : cache ? instance.GetTextureCached(path, null) : LoadTexture(path, game);
        }

        private static Texture2D LoadTexture(string path, Game game)
        {
            string extension = Path.GetExtension(path);
            Texture2D result = null;
            try
            {
                switch (extension)
                {
                    case string _ when ".dds".Equals(extension, StringComparison.OrdinalIgnoreCase):
                        {
                            if (File.Exists(path))
                                DDSLib.DDSFromFile(path, game.GraphicsDevice, true, out result);
                            else
                            {
                                LogDdsFallback(ApplicationSession.GetLogger(typeof(TextureManager)), path);
                                result = LoadTexture(Path.ChangeExtension(path, "ace"), game);
                            }
                            break;
                        }
                    case string _ when ".ace".Equals(extension, StringComparison.OrdinalIgnoreCase):
                        {
                            string alternativeTexture;
                            if (File.Exists(alternativeTexture = Path.ChangeExtension(path, "dds")))
                                result = LoadTexture(alternativeTexture, game);
                            else if (File.Exists(path))
                            {
                                result = AceFile.Texture2DFromFile(game.GraphicsDevice, path);
                            }
                            break;
                        }
                    case string _ when ".gif".Equals(extension, StringComparison.OrdinalIgnoreCase):
                    case string _ when ".jpg".Equals(extension, StringComparison.OrdinalIgnoreCase):
                    case string _ when ".jpeg".Equals(extension, StringComparison.OrdinalIgnoreCase):
                    case string _ when ".png".Equals(extension, StringComparison.OrdinalIgnoreCase):
                        {
                            if (File.Exists(path))
                            {
                                using (FileStream stream = File.OpenRead(path))
                                    result = Texture2D.FromStream(game.GraphicsDevice, stream);
                            }
                            break;
                        }
                    case string _ when ".bmp".Equals(extension, StringComparison.OrdinalIgnoreCase):
                        {
                            if (File.Exists(path))
                            {
                                using (System.Drawing.Image image = System.Drawing.Image.FromFile(path))
                                {
                                    using (MemoryStream memoryStream = new MemoryStream())
                                    {
                                        image.Save(memoryStream, System.Drawing.Imaging.ImageFormat.Png);
                                        memoryStream.Position = 0;
                                        return Texture2D.FromStream(game.GraphicsDevice, memoryStream);
                                    }
                                }
                            }
                            break;
                        }
                    default:
                        LogUnsupportedTexture(ApplicationSession.GetLogger(typeof(TextureManager)), path);
                        break;
                }
                if (result == null)
                    LogUnavailableTexture(ApplicationSession.GetLogger(typeof(TextureManager)), Path.GetFileName(path));
            }
            catch (Exception ex) when (ex is SystemException)
            {
                LogSkippedTexture(ApplicationSession.GetLogger(typeof(TextureManager)), path, ex);
            }
            return result;
        }
    }
}
