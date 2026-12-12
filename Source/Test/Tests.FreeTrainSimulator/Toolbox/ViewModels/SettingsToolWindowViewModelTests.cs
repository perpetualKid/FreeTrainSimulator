using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Graphics;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Toolbox.Settings;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;
using FreeTrainSimulator.Toolbox.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Toolbox.ViewModels
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class SettingsToolWindowViewModelTests
    {
        // Test double for the live-map side effects. It mirrors the model writes the production GameWindow
        // performs (so model-state assertions stay meaningful) and counts the calls the side-effect tests care
        // about. Item visibility is intentionally absent: the bridge writes that straight to the model.
        private sealed class FakeSettingsApplier : ISettingsApplier
        {
            private readonly ProfileToolboxSettingsModel toolboxSettings;
            private readonly ProfileUserSettingsModel userSettings;

            public FakeSettingsApplier(ProfileToolboxSettingsModel toolboxSettings, ProfileUserSettingsModel userSettings)
            {
                this.toolboxSettings = toolboxSettings;
                this.userSettings = userSettings;
            }

            public int FontOutlineWrites { get; private set; }

            public int ReapplyCount { get; private set; }

            public void ApplyEnableLogging(bool value)
                => userSettings.LogLevel = value ? TraceEventType.Verbose : TraceEventType.Critical;

            public void ApplyFontOutline(bool value)
            {
                FontOutlineWrites++;
                toolboxSettings.FontOutline = value;
            }

            public void ApplyRealTrackWidth(bool value)
                => toolboxSettings.LimitTrackWidth = !value;

            public void ApplyColorPreference(ColorSetting setting, string colorName)
                => toolboxSettings.ColorSettings[setting] = colorName;

            public void ReapplyAppearance()
                => ReapplyCount++;

            public void ApplyLanguage(string language)
                => userSettings.Language = language;
        }

        private static SettingsToolWindow CreateBridge(ProfileToolboxSettingsModel toolboxSettings, ProfileUserSettingsModel userSettings)
            => new SettingsToolWindow(toolboxSettings, userSettings, new FakeSettingsApplier(toolboxSettings, userSettings));

        [TestMethod]
        public void WhenEnableLoggingSetThenUserSettingsLogLevelChanges()
        {
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel()
            {
                LogLevel = TraceEventType.Critical
            };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(new ProfileToolboxSettingsModel(), userSettings)))
            {
                settingsToolWindowViewModel.EnableLogging = true;

                Assert.AreNotEqual(TraceEventType.Critical, userSettings.LogLevel);
            }
        }

        [TestMethod]
        public void WhenRestoreLastViewSetThenToolboxSettingsChange()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { RestoreLastView = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                settingsToolWindowViewModel.RestoreLastView = true;

                Assert.IsTrue(toolboxSettings.RestoreLastView);
            }
        }

        [TestMethod]
        public void WhenFontOutlineSetThenToolboxSettingsChange()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                settingsToolWindowViewModel.FontOutline = true;

                Assert.IsTrue(toolboxSettings.FontOutline);
            }
        }

        [TestMethod]
        public void WhenRealTrackWidthSetThenLimitTrackWidthIsInverted()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { LimitTrackWidth = true };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                settingsToolWindowViewModel.RealTrackWidth = true;

                Assert.IsFalse(toolboxSettings.LimitTrackWidth);
            }
        }

        [TestMethod]
        public void WhenSetThenOptimisticGetterReflectsValueImmediately()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                settingsToolWindowViewModel.FontOutline = true;

                Assert.IsTrue(settingsToolWindowViewModel.FontOutline);
            }
        }

        [TestMethod]
        public void WhenSetToSameValueThenSideEffectCallbackIsNotInvoked()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = true };
            FakeSettingsApplier applier = new FakeSettingsApplier(toolboxSettings, new ProfileUserSettingsModel());
            SettingsToolWindow bridge = new SettingsToolWindow(toolboxSettings, new ProfileUserSettingsModel(), applier);
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(bridge))
            {
                settingsToolWindowViewModel.FontOutline = true;

                Assert.AreEqual(0, applier.FontOutlineWrites);
            }
        }

        [TestMethod]
        public void WhenStartThenGettersAreReSyncedFromModels()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                toolboxSettings.FontOutline = true;

                settingsToolWindowViewModel.Start();

                Assert.IsTrue(settingsToolWindowViewModel.FontOutline);
            }
        }

        [TestMethod]
        public void WhenStartReSyncsThenChangeNotificationIsRaised()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                toolboxSettings.FontOutline = true;
                bool raised = false;
                settingsToolWindowViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsToolWindowViewModel.FontOutline))
                    raised = true;
            };

                settingsToolWindowViewModel.Start();

                Assert.IsTrue(raised);
            }
        }

        [TestMethod]
        public void WhenVisibilityItemUncheckedThenViewSettingChanges()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            toolboxSettings.ViewSettings[MapContentType.Tracks] = true;
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                VisibilityItemViewModel item = settingsToolWindowViewModel.TrackVisibilityGroup.Items.Single(i => i.Setting == MapContentType.Tracks);

                item.IsVisible = false;

                Assert.IsFalse(toolboxSettings.ViewSettings[MapContentType.Tracks]);
            }
        }

        [STATestMethod]
        [DataRow("TrackVisibilitySection")]
        [DataRow("RoadVisibilitySection")]
        [DataRow("InteractiveVisibilitySection")]
        public void WhenGroupCheckboxIsToggledThenOnlyItsLayersChangeInOneQueuedOperation(string sectionName)
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel();
            Queue<Action> writes = new Queue<Action>();
            SettingsToolWindow bridge = new SettingsToolWindow(toolboxSettings, userSettings, new FakeSettingsApplier(toolboxSettings, userSettings), action =>
            {
                writes.Enqueue(action);
                return Task.CompletedTask;
            });
            using (SettingsToolWindowViewModel viewModel = new SettingsToolWindowViewModel(bridge))
            {
                SettingsToolView view = new SettingsToolView { DataContext = viewModel, SelectedTabIndex = 2 };
                Window host = new Window { Content = view, Width = 300, Height = 410, ShowInTaskbar = false };
                try
                {
                    host.Show();
                    host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Expander section = (Expander)view.FindName(sectionName);
                    VisibilityGroupViewModel group = (VisibilityGroupViewModel)section.DataContext;
                    VisibilityItemViewModel first = group.Items[0];
                    VisibilityItemViewModel[] otherItems = new[] { viewModel.TrackVisibilityGroup, viewModel.RoadVisibilityGroup, viewModel.InteractiveVisibilityGroup }
                        .Where(other => other != group).SelectMany(other => other.Items).Concat(viewModel.OtherVisibilityItems).ToArray();
                    bool[] otherVisibility = otherItems.Select(item => bridge.GetItemVisibility(item.Setting)).ToArray();
                    group.IsVisible = false;
                    while (writes.TryDequeue(out Action write))
                        write();
                    first.IsVisible = true;
                    writes.Dequeue()();

                    CheckBox groupBox = (CheckBox)section.Template.FindName("GroupVisibility", section);
                    IToggleProvider toggle = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(groupBox).GetPattern(PatternInterface.Toggle);
                    IToggleProvider disclosure = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)section.Template.FindName("HeaderSite", section)).GetPattern(PatternInterface.Toggle);
                    Assert.AreEqual(ToggleState.Indeterminate, toggle.ToggleState);
                    Assert.AreEqual(group.Label, groupBox.Content);
                    Assert.AreEqual(group.ToggleHint, groupBox.ToolTip);
                    disclosure.Toggle();
                    Assert.IsFalse(section.IsExpanded);
                    Assert.IsEmpty(writes);

                    toggle.Toggle();
                    Assert.AreEqual(ToggleState.On, toggle.ToggleState);
                    Assert.IsFalse(section.IsExpanded);
                    Assert.IsTrue(group.Items.All(item => item.IsVisible));
                    Assert.HasCount(1, writes);
                    Assert.IsFalse(bridge.GetItemVisibility(group.Items[1].Setting));
                    writes.Dequeue()();
                    Assert.IsTrue(group.Items.All(item => bridge.GetItemVisibility(item.Setting)));

                    toggle.Toggle();
                    Assert.AreEqual(ToggleState.Off, toggle.ToggleState);
                    Assert.IsFalse(section.IsExpanded);
                    Assert.IsTrue(group.Items.All(item => !item.IsVisible));
                    Assert.HasCount(1, writes);
                    writes.Dequeue()();
                    Assert.IsTrue(group.Items.All(item => !bridge.GetItemVisibility(item.Setting)));
                    Assert.AreSequenceEqual(otherVisibility, otherItems.Select(item => bridge.GetItemVisibility(item.Setting)).ToArray());

                    toolboxSettings.ViewSettings[first.Setting] = true;
                    viewModel.Start();
                    Assert.AreEqual(ToggleState.Indeterminate, toggle.ToggleState);
                    Assert.IsEmpty(writes);
                }
                finally
                {
                    host.Close();
                }
            }
        }

        [TestMethod]
        public void WhenColorItemChangedThenColorSettingChanges()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                ColorItemViewModel item = settingsToolWindowViewModel.ColorItems.Single(i => i.Setting == ColorSetting.RailTrack);

                item.UserSelectColorName(nameof(Microsoft.Xna.Framework.Color.Red));

                Assert.AreEqual(nameof(Microsoft.Xna.Framework.Color.Red), toolboxSettings.ColorSettings[ColorSetting.RailTrack]);
            }
        }

        [TestMethod]
        public void WhenStartThenVisibilityItemsAreReSyncedFromModel()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            toolboxSettings.ViewSettings[MapContentType.Tracks] = true;
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                toolboxSettings.ViewSettings[MapContentType.Tracks] = false;

                settingsToolWindowViewModel.Start();

                Assert.IsFalse(settingsToolWindowViewModel.TrackVisibilityGroup.Items.Single(i => i.Setting == MapContentType.Tracks).IsVisible);
            }
        }

        [TestMethod]
        public void WhenStartThenColorItemsAreReSyncedFromModel()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                toolboxSettings.ColorSettings[ColorSetting.RailTrack] = nameof(Microsoft.Xna.Framework.Color.Red);

                settingsToolWindowViewModel.Start();

                Assert.AreEqual(nameof(Microsoft.Xna.Framework.Color.Red), settingsToolWindowViewModel.ColorItems.Single(i => i.Setting == ColorSetting.RailTrack).SelectedColorName);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenColorRevertsToDefault()
        {
            string defaultColor = new ProfileToolboxSettingsModel().ColorSettings[ColorSetting.RailTrack];
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            toolboxSettings.ColorSettings[ColorSetting.RailTrack] = nameof(Microsoft.Xna.Framework.Color.Red);
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.AreEqual(defaultColor, settingsToolWindowViewModel.ColorItems.Single(i => i.Setting == ColorSetting.RailTrack).SelectedColorName);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenVisibilityRevertsToDefault()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            toolboxSettings.ViewSettings[MapContentType.Tracks] = false;
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.IsTrue(settingsToolWindowViewModel.TrackVisibilityGroup.Items.Single(i => i.Setting == MapContentType.Tracks).IsVisible);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenFontOutlineRevertsToDefault()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { FontOutline = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.IsTrue(settingsToolWindowViewModel.FontOutline);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenRealTrackWidthRevertsToDefault()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel() { LimitTrackWidth = false };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(toolboxSettings, new ProfileUserSettingsModel())))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.IsFalse(settingsToolWindowViewModel.RealTrackWidth);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenLoggingIsUnchanged()
        {
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel() { LogLevel = TraceEventType.Verbose };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(new ProfileToolboxSettingsModel(), userSettings)))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.AreEqual(TraceEventType.Verbose, userSettings.LogLevel);
                Assert.IsTrue(settingsToolWindowViewModel.EnableLogging);
            }
        }

        [TestMethod]
        public async Task WhenResetToDefaultsThenReapplyCallbackIsInvoked()
        {
            ProfileToolboxSettingsModel toolboxSettings = new ProfileToolboxSettingsModel();
            FakeSettingsApplier applier = new FakeSettingsApplier(toolboxSettings, new ProfileUserSettingsModel());
            SettingsToolWindow bridge = new SettingsToolWindow(toolboxSettings, new ProfileUserSettingsModel(), applier);
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(bridge))
            {
                await settingsToolWindowViewModel.ResetToDefaultsAsync().ConfigureAwait(false);

                Assert.AreEqual(1, applier.ReapplyCount);
            }
        }

        [TestMethod]
        public async Task WhenResetIsQueuedThenCompletionIncludesRefreshingBoundSettings()
        {
            ProfileToolboxSettingsModel settings = new ProfileToolboxSettingsModel() { FontOutline = false };
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel();
            TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action applyReset = null;
            SettingsToolWindow bridge = new SettingsToolWindow(settings, userSettings, new FakeSettingsApplier(settings, userSettings), action =>
            {
                applyReset = action;
                return completion.Task;
            });
            using (SettingsToolWindowViewModel viewModel = new SettingsToolWindowViewModel(bridge))
            {
                Task reset = viewModel.ResetToDefaultsAsync();
                bool waitedForOwner = !reset.IsCompleted;
                applyReset();
                completion.SetResult();
                await reset.ConfigureAwait(false);

                Assert.AreEqual((true, true), (waitedForOwner, viewModel.FontOutline));
            }
        }

        [TestMethod]
        public async Task WhenResetDispatchFailsThenCallerReceivesFailure()
        {
            ProfileToolboxSettingsModel settings = new ProfileToolboxSettingsModel();
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel();
            InvalidOperationException expected = new InvalidOperationException("Reset was rejected.");
            SettingsToolWindow bridge = new SettingsToolWindow(settings, userSettings, new FakeSettingsApplier(settings, userSettings),
                _ => Task.FromException(expected));
            using (SettingsToolWindowViewModel viewModel = new SettingsToolWindowViewModel(bridge))
            {
                InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => viewModel.ResetToDefaultsAsync()).ConfigureAwait(false);

                Assert.AreSame(expected, actual);
            }
        }

        [TestMethod]
        public void WhenCreatedThenAvailableLanguagesIncludeSystemDefault()
        {
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(new ProfileToolboxSettingsModel(), new ProfileUserSettingsModel())))
            {
                Assert.IsTrue(settingsToolWindowViewModel.AvailableLanguages.Any(option => option.Code.Length == 0));
            }
        }

        [TestMethod]
        public void WhenLanguageIsEmptyThenSelectedLanguageIsSystemDefault()
        {
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel() { Language = string.Empty };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(new ProfileToolboxSettingsModel(), userSettings)))
            {
                Assert.AreEqual(string.Empty, settingsToolWindowViewModel.SelectedLanguage.Code);
            }
        }

        [TestMethod]
        public void WhenSelectedLanguageChangedThenUserSettingsLanguageChanges()
        {
            ProfileUserSettingsModel userSettings = new ProfileUserSettingsModel() { Language = string.Empty };
            using (SettingsToolWindowViewModel settingsToolWindowViewModel = new SettingsToolWindowViewModel(CreateBridge(new ProfileToolboxSettingsModel(), userSettings)))
            {
                settingsToolWindowViewModel.UserSelectLanguage(new LanguageOption()
                {
                    Code = "de",
                    DisplayName = "Deutsch"
                });

                Assert.AreEqual("de", userSettings.Language);
            }
        }
    }
}