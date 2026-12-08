using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Graphics;
using FreeTrainSimulator.Graphics.Window;
using FreeTrainSimulator.Graphics.Window.Controls;
using FreeTrainSimulator.Graphics.Window.Controls.Layout;

using GetText;

using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Processes;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.Multiplayer;

namespace Orts.ActivityRunner.Viewer3D.PopupWindows
{
    internal sealed class QuitWindow : WindowBase
    {
        private readonly UserCommandController<UserCommand> userCommandController;
        private readonly Viewer viewer;
        private bool replayCutoffChoice;
        private bool recoverySegmentChoice;

        public QuitWindow(WindowManager owner, Point relativeLocation, Viewer viewer, Catalog catalog = null) :
            base(owner, (catalog ??= CatalogManager.Catalog).GetString("Pause Menu"), relativeLocation, new Point(320, 112), catalog)
        {
            Modal = true;
            ZOrder = 100;
            userCommandController = owner.UserCommandController as UserCommandController<UserCommand>;
            this.viewer = viewer;
            if (MultiPlayerManager.IsMultiPlayer())
                Resize(new Point(320, 95));
        }

        protected override ControlLayout Layout(ControlLayout layout, float headerScaling)
        {
            layout = base.Layout(layout, 1.5f);

            ControlLayout buttonLine = layout.AddLayoutHorizontal((int)(Owner.TextFontDefault.Height * 1.5));
            Label quitLabel = new Label(this, layout.RemainingWidth, Owner.TextFontDefault.Height, Catalog.GetString($"Quit {RuntimeInfo.ApplicationName} ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GameQuit]})"), HorizontalAlignment.Center);
            quitLabel.OnClick += QuitLabel_OnClick;
            buttonLine.Add(quitLabel);
            layout.AddHorizontalSeparator();
            if (!MultiPlayerManager.IsMultiPlayer())
            {
                buttonLine = layout.AddLayoutHorizontal((int)(Owner.TextFontDefault.Height * 1.5));
                Label saveLabel = new Label(this, layout.RemainingWidth, Owner.TextFontDefault.Height, Catalog.GetString($"Save your game ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GameSave]})"), HorizontalAlignment.Center);
                saveLabel.OnClick += SaveLabel_OnClick;
                buttonLine.Add(saveLabel);
                layout.AddHorizontalSeparator();
            }
            if (replayCutoffChoice)
            {
                buttonLine = layout.AddLayoutHorizontal((int)(Owner.TextFontDefault.Height * 1.5));
                Label replayLabel = new Label(this, layout.RemainingWidth, Owner.TextFontDefault.Height, Catalog.GetString("Continue replay"), HorizontalAlignment.Center);
                replayLabel.OnClick += ContinueReplayLabel_OnClick;
                buttonLine.Add(replayLabel);
                layout.AddHorizontalSeparator();
            }
            if (recoverySegmentChoice)
            {
                buttonLine = layout.AddLayoutHorizontal((int)(Owner.TextFontDefault.Height * 1.5));
                Label segmentLabel = new Label(this, layout.RemainingWidth, Owner.TextFontDefault.Height, Catalog.GetString("Start a new recovery segment"), HorizontalAlignment.Center);
                segmentLabel.OnClick += RecoverySegmentLabel_OnClick;
                buttonLine.Add(segmentLabel);
                layout.AddHorizontalSeparator();
            }
            buttonLine = layout.AddLayoutHorizontal((int)(Owner.TextFontDefault.Height * 1.5));
            Label continueLabel = new Label(this, layout.RemainingWidth, Owner.TextFontDefault.Height, Catalog.GetString($"Continue playing ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GamePauseMenu]})"), HorizontalAlignment.Center);
            continueLabel.OnClick += ContinueLabel_OnClick;
            buttonLine.Add(continueLabel);
            return layout;
        }

        private void ContinueLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            _ = Close();
        }

        private void ContinueReplayLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            viewer.ContinueReplay();
            _ = Close();
        }

        private async void SaveLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            await viewer.Game.State.Save().ConfigureAwait(false);
        }

        private void QuitLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            (Owner.Game as GameHost).PopState();
        }

        private void RecoverySegmentLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            if (viewer.CanRequestRecoverySegment)
                viewer.RequestRecoverySegment();
        }

        private void RefreshRecoverySegmentChoice()
        {
            bool atCutoff = viewer.Log.ReplayCutoff && !viewer.AwaitingCommandJournalTakeover;
            bool offerSegment = viewer.CanRequestRecoverySegment;
            if (replayCutoffChoice != atCutoff || recoverySegmentChoice != offerSegment)
            {
                replayCutoffChoice = atCutoff;
                recoverySegmentChoice = offerSegment;
                Resize(new Point(320, MultiPlayerManager.IsMultiPlayer() ? 95 : 112 + (atCutoff ? 32 : 0) + (offerSegment ? 32 : 0)));
            }
        }

        public override bool Open()
        {
            if (!Visible)
                RefreshRecoverySegmentChoice();
            bool result = base.Open();
            if (result)
            {
                userCommandController.AddEvent(UserCommand.GamePauseMenu, KeyEventType.KeyPressed, QuitGame, true);
                userCommandController.AddEvent(UserCommand.GameSave, KeyEventType.KeyPressed, SaveGame, true);
            }
            return result;
        }

        public override bool Close()
        {
            userCommandController.RemoveEvent(UserCommand.GamePauseMenu, KeyEventType.KeyPressed, QuitGame);
            userCommandController.RemoveEvent(UserCommand.GameSave, KeyEventType.KeyPressed, SaveGame);
            if (!viewer.AwaitingCommandJournalTakeover && (viewer.Log.ReplayCutoff || viewer.Log.Status is ReplayPlaybackState.Blocked or ReplayPlaybackState.Failed))
            {
                viewer.TakeOverReplay();
                viewer.ResumeReplaying();
            }
            else
                viewer.ResumeReplaying();
            return base.Close();
        }

        private void QuitGame(UserCommandArgs args)
        {
            args.Handled = true;
            _ = Close();
        }

        private async void SaveGame(UserCommandArgs args)
        {
            args.Handled = true;
            await viewer.Game.State.Save().ConfigureAwait(false);
        }
    }
}
