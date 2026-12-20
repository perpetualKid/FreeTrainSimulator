// COPYRIGHT 2013, 2014 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

// This file is the responsibility of the 3D & Environment Team. 

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Microsoft.Xna.Framework;

namespace Orts.ActivityRunner.Processes
{
    /// <summary>
    /// Provides the foundation for running the game.
    /// </summary>
    public sealed class GameHost : Game
    {
        internal SystemProcess SystemProcess { get; }

        /// <summary>
        /// Gets the <see cref="ProfileUserSettingsModel"/> user settings for the game.
        /// </summary>
        public ProfileUserSettingsModel UserSettings { get; }

        /// <summary>
        /// Exposes access to the <see cref="RenderProcess"/> for the game.
        /// </summary>
        internal RenderProcess RenderProcess { get; }

        /// <summary>
        /// Exposes access to the <see cref="UpdaterProcess"/> for the game.
        /// </summary>
        internal UpdaterProcess UpdaterProcess { get; }

        /// <summary>
        /// Exposes access to the <see cref="LoaderProcess"/> for the game.
        /// </summary>
        internal LoaderProcess LoaderProcess { get; }

        /// <summary>
        /// Exposes access to the <see cref="SoundProcess"/> for the game.
        /// </summary>
        internal SoundProcess SoundProcess { get; }

        /// <summary>
        /// Exposes access to the <see cref="WebServer"/> for the game.
        /// </summary>
        internal WebServerProcess WebServerProcess { get; }

        public EnumArray<INameValueInformationProvider, DiagnosticInfo> SystemInfo { get; } = new EnumArray<INameValueInformationProvider, DiagnosticInfo>();

        /// <summary>
        /// Gets the current <see cref="GameState"/>, if there is one, or <c>null</c>.
        /// </summary>
        internal GameState State => gameStates.Count > 0 ? gameStates.Peek() : null;

        private readonly Stack<GameState> gameStates;
        private bool processesStopped;
        private volatile bool sessionExitRequested;
        private volatile bool inGameQuitRequested;
        private volatile bool fatalExitReported;

        // Registered by the loader or by the updater at recovery takeover; invoked once after the workers join.
        internal Action<bool> FinishSessionShutdown { private get; set; }
        internal bool SessionExitRequested => sessionExitRequested;

        internal void RequestSessionExit() => sessionExitRequested = true;

        internal void QuitFromPauseMenu()
        {
            inGameQuitRequested = true;
            PopState();
        }

        public GameComponentCollection GameComponents { get; } = new GameComponentCollection();

        /// <summary>
        /// Initializes a new instance of the <see cref="GameHost"/> based on the specified <see cref="UserSettings"/>.
        /// </summary>
        /// <param name="settings">The <see cref="UserSettings"/> for the game to use.</param>
        public GameHost(ProfileUserSettingsModel userSettings)
        {
            UserSettings = userSettings;
            Exiting += GameExiting;
            RenderProcess = new RenderProcess(this);
            UpdaterProcess = new UpdaterProcess(this);
            LoaderProcess = new LoaderProcess(this);
            SoundProcess = new SoundProcess(this);
            WebServerProcess = new WebServerProcess(this);
            gameStates = new Stack<GameState>();
            SystemProcess = new SystemProcess(this);
        }

        protected override void Initialize()
        {
            base.Initialize();
            RenderProcess.Initialize();
        }

        protected override void LoadContent()
        {
            base.LoadContent();
        }

        protected override void BeginRun()
        {
            // At this point, GraphicsDevice is initialized and set up.
            SoundProcess.Start();
            LoaderProcess.Start();
            UpdaterProcess.Start();
            RenderProcess.Start();
            WebServerProcess.Start();
            SystemProcess.Start();
            base.BeginRun();
        }

        protected override void Update(GameTime gameTime)
        {
            // The first Update() is called before the window is displayed, with a gameTime == 0. The second is called
            // after the window is displayed.
            //if (!addedComponents.IsEmpty)
            //    while (addedComponents.TryDequeue(out GameComponent component))
            //        component.Initialize();
            if (sessionExitRequested || State == null)
                Exit();
            else
            {
                RenderProcess.Update(gameTime);
                SystemInfo[DiagnosticInfo.System].DetailInfo["Resolution"] = Window.ClientBounds.ToString();// need to update from main/render thread otherwise results are invalid
            }
//            base.Update(gameTime);
        }

        protected override bool BeginDraw()
        {
            RenderProcess.BeginDraw();
            return true;
        }

        protected override void Draw(GameTime gameTime)
        {
            RenderProcess.Draw(gameTime);
            base.Draw(gameTime);
        }

        protected override void EndDraw()
        {
            RenderProcess.EndDraw();
            base.EndDraw();
        }

        protected override async void EndRun()
        {
            base.EndRun();
            StopProcesses();
            RenderProcess.Stop();

            _ = await UserSettings.Parent.UpdateRuntimeUserSettingsModel(UserSettings, CancellationToken.None).ConfigureAwait(false);
        }

        private void GameExiting(object sender, EventArgs e)
        {
            StopProcesses();
            while (State != null)
                PopState();
        }

        private void StopProcesses()
        {
            if (processesStopped)
                return;

            LoaderProcess.Stop();
            UpdaterProcess.Stop();
            SoundProcess.Stop();
            WebServerProcess.Stop();
            SystemProcess.Stop();

            // Cancellation is cooperative; keep states and graphics alive until workers actually exit.
            LoaderProcess.WaitForTermination();
            UpdaterProcess.WaitForTermination();
            SoundProcess.WaitForTermination();
            SystemProcess.WaitForTermination();
            processesStopped = true;
            Action<bool> finishShutdown = FinishSessionShutdown;
            FinishSessionShutdown = null;
            finishShutdown?.Invoke(inGameQuitRequested && !fatalExitReported);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                StopProcesses();
            base.Dispose(disposing);
        }

        internal void PushState(GameState state)
        {
            LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            state.Game = this;
            gameStates.Push(state);
            Trace.TraceInformation($"Game.PushState({state.GetType().Name})  {string.Join(" | ", gameStates.Select(s => s.GetType().Name).ToArray())}");
        }

        internal void PopState()
        {
            // Pause-menu commands can run on the updater; defer shutdown so it never joins itself.
            if (FinishSessionShutdown != null && !processesStopped)
            {
                RequestSessionExit();
                return;
            }

            State.Dispose();
            gameStates.Pop();
            Trace.TraceInformation($"Game.PopState()  {string.Join(" | ", gameStates.Select(s => s.GetType().Name).ToArray())}");
        }

        internal void ReplaceState(GameState state)
        {
            LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            if (State != null)
            {
                State.Dispose();
                gameStates.Pop();
            }
            state.Game = this;
            gameStates.Push(state);
            Trace.TraceInformation($"Game.ReplaceState({state.GetType().Name})  {string.Join(" | ", gameStates.Select(s => s.GetType().Name).ToArray())}");
        }

        /// <summary>
        /// Reports an <see cref="Exception"/> to the log file and/or user, exiting the game in the process.
        /// </summary>
        /// <param name="error">The <see cref="Exception"/> to report.</param>
        public void ProcessReportError(Exception error)
        {
            fatalExitReported = true;
            // Log the error first in case we're burning.
            ApplicationSession.Current?.ReportCrash(error);
            // Show the user that it's all gone horribly wrong.
            if (UserSettings.ErrorDialogEnabled)
            {
                string errorSummary = error?.GetType().FullName + ": " + error.Message;
                string logFile = ApplicationSession.Current?.CrashPath ?? ApplicationSession.Current?.LogPath;
                DialogResult openTracker = MessageBox.Show($"A fatal error has occured and {RuntimeInfo.ProductName} cannot continue.\n\n" +
                        $"    {errorSummary}\n\n" +
                        $"This error may be due to bad data or a bug. You can help improve {RuntimeInfo.ProductName} by reporting this error in our bug tracker at {LoggingUtil.BugTrackerUrl} and attaching the log file {logFile}.\n\n" +
                        ">>> Click OK to report this error on the GitHub bug tracker <<<",
                        $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OKCancel, MessageBoxIcon.Error);
                if (openTracker == DialogResult.OK)
                    FreeTrainSimulator.Common.Info.SystemInfo.OpenBrowser(LoggingUtil.BugTrackerUrl);
            }
            // Stop the world!
            Exit();
        }
    }
}
