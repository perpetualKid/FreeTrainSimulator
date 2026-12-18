
using System;
using System.Diagnostics;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Graphics;
using FreeTrainSimulator.Graphics.Window;
using FreeTrainSimulator.Graphics.Window.Controls;
using FreeTrainSimulator.Graphics.Window.Controls.Layout;

using GetText;

using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Processes;
using Orts.Simulation;
using Orts.Simulation.Activities;

namespace Orts.ActivityRunner.Viewer3D.PopupWindows
{
    internal sealed class ActivityWindow : WindowBase
    {
        private readonly UserCommandController<UserCommand> userCommandController;
#pragma warning disable CA2213 // Disposable fields should be disposed
        private TextBox messageText;
        private Label eventHeader;
        private Label gameSaveLabel;
        private Label resumeGameLabel;
        private Label quitLabel;
#pragma warning restore CA2213 // Disposable fields should be disposed
        private EventWrapper currentEvent;
        private int currentTriggerCount;
        private bool focused;
        private readonly Viewer viewer;
        private long openTime;

        public ActivityWindow(WindowManager owner, Point relativeLocation, Viewer viewer, Catalog catalog = null) :
            base(owner, (catalog ??= CatalogManager.Catalog).GetString("Activity Events"), relativeLocation, new Point(600, 220), catalog)
        {
            Modal = true;
            userCommandController = owner.UserCommandController as UserCommandController<UserCommand>;
            this.viewer = viewer;
        }

        protected override ControlLayout Layout(ControlLayout layout, float headerScaling = 1)
        {
            layout = base.Layout(layout, headerScaling);
            ControlLayout line = layout.AddLayoutHorizontalLineOfText();
            line.Add(new Label(this, 80, line.RemainingHeight, Catalog.GetString("Event:")));
            line.Add(eventHeader = new Label(this, line.RemainingWidth, line.RemainingHeight, null));
            layout.AddHorizontalSeparator();
            layout.Add(messageText = new TextBox(this, layout.RemainingWidth, layout.RemainingHeight - (int)(1.5 * Owner.TextFontDefault.Height), null, true));
            layout.AddHorizontalSeparator();
            line = layout.AddLayoutHorizontalLineOfText();
            int columnWidth = line.RemainingWidth / 3;
            line.Add(gameSaveLabel = new Label(this, columnWidth, line.RemainingHeight, Catalog.GetString($"Save game ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GameSave]})"), HorizontalAlignment.Center));
            gameSaveLabel.OnClick += GameSaveLabel_OnClick;
            line.Add(resumeGameLabel = new Label(this, columnWidth, line.RemainingHeight, Catalog.GetString($"Resume ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GamePause]})"), HorizontalAlignment.Center));
            resumeGameLabel.OnClick += ResumeGameLabel_OnClick;
            line.Add(quitLabel = new Label(this, columnWidth, line.RemainingHeight, Catalog.GetString($"Quit game ({viewer.UserSettings.KeyboardSettings.UserCommands[UserCommand.GameQuit]})"), HorizontalAlignment.Center));
            quitLabel.OnClick += QuitLabel_OnClick;
            return layout;
        }

        private void QuitLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            if (Simulator.Instance.IsReplaying)
                Simulator.Instance.Confirmer.Confirm(CabControl.Activity, CabSetting.On);
            (Owner.Game as GameHost).PopState();
        }

        private void ResumeGameLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            _ = Close();
        }

        private async void GameSaveLabel_OnClick(object sender, MouseClickEventArgs e)
        {
            await viewer.Game.State.Save().ConfigureAwait(false);
        }

        protected override void Update(GameTime gameTime, bool shouldUpdate)
        {
            if (focused && currentEvent != null)
            {
                if (Simulator.Instance.ActivityRun?.IsPendingEvent(currentEvent) != true)
                {
                    Simulator.Instance.Confirmer.Confirm(CabControl.Activity, CabSetting.On);
                    _ = DismissWindow();
                }
                // Playback owns the recorded wall-time wait; the live timer must not preempt it.
                else if (!viewer.AwaitingCommandJournalTakeover && !viewer.Log.ReplayActive && currentEvent.ActivityEvent.OrtsContinue >= 0 && Stopwatch.GetElapsedTime(openTime).TotalSeconds >= currentEvent.ActivityEvent.OrtsContinue)
                {
                    _ = Close();
                }
            }
            base.Update(gameTime, shouldUpdate);
        }

        protected override void FocusSet()
        {
            base.FocusSet();
            focused = true;
        }

        protected override void FocusLost()
        {
            base.FocusLost();
            focused = false;
        }

        public void OpenFromEvent(EventWrapper triggeredEvent)
        {
            if (!ReferenceEquals(currentEvent, triggeredEvent) || currentTriggerCount != triggeredEvent.TimesTriggered)
            {
                currentEvent = triggeredEvent;
                currentTriggerCount = triggeredEvent.TimesTriggered;
                messageText.SetText(currentEvent.ActivityEvent.Outcomes.DisplayMessage);
                eventHeader.Text = currentEvent.ActivityEvent.Name;
                openTime = Stopwatch.GetTimestamp();
            }
            if (!Visible)
                _ = Open();
        }

        public override bool Open()
        {
            bool result = base.Open();
            if (result)
            {
                userCommandController.AddEvent(UserCommand.GamePause, KeyEventType.KeyPressed, CloseAction, true);
                userCommandController.AddEvent(UserCommand.GameSave, KeyEventType.KeyPressed, SaveAction, true);
            }
            return result;
        }

        public override bool Close()
        {
            bool takingOver = false;
            if (currentEvent != null && Simulator.Instance.ActivityRun?.IsPendingEvent(currentEvent) == true)
            {
                takingOver = viewer.AwaitingCommandJournalTakeover;
                if (takingOver)
                    viewer.TakeOverRecoveredCommandJournal();
                else if (viewer.Log.AuthoredActivityJournalOwnsPopup)
                    return false;
            }
            bool replaying = Simulator.Instance.IsReplaying;
            // Time spent parked at the old endpoint is not part of the new branch.
            if (currentEvent != null && viewer.Log.AcknowledgeActivity(currentEvent, takingOver ? 0 : Stopwatch.GetElapsedTime(openTime).TotalSeconds) && replaying)
                Simulator.Instance.Confirmer.Confirm(CabControl.Activity, CabSetting.On);
            return DismissWindow();
        }

        private bool DismissWindow()
        {
            currentEvent = null;
            userCommandController.RemoveEvent(UserCommand.GamePause, KeyEventType.KeyPressed, CloseAction);
            userCommandController.RemoveEvent(UserCommand.GameSave, KeyEventType.KeyPressed, SaveAction);
            return base.Close();
        }

        private async void SaveAction(UserCommandArgs args)
        {
            args.Handled = true;
            await viewer.Game.State.Save().ConfigureAwait(false);
        }

        private void CloseAction(UserCommandArgs args)
        {
            args.Handled = true;
            _ = Close();
        }


    }
}
