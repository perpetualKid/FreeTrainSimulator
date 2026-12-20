# New in this version

## Features

- Toolbox is released as the replacement for the legacy TrackViewer. It provides route inspection and navigation, train-path creation and editing, saved-path comparison and combination, repair workflows, path charts, and native FTS model persistence. See the [Toolbox wiki](https://github.com/perpetualKid/FreeTrainSimulator/wiki/Toolbox) for supported workflows and boundaries.
- Updated Monogame version 3.8.6.1
- Toolbox has been reworked into a modern, dockable IDE-style desktop application, with movable, floating, auto-hiding, and tabbed tool windows arranged around the central map view:
  - Tool windows for Routes, Settings, Route Navigation, Train Path details, Location, Logging, Help, and Debug information
  - Settings tool window with separate tabs for general options, item colors, and item visibility, plus a "Reset to Defaults" action
  - Route Navigation to center the map on stations, platforms, and sidings by name, or to locate track items and track nodes by index
  - Always-on status bar showing tile, track, and item information under the mouse pointer
  - Window layout, undocked tool window sizes, and main window placement are remembered between sessions and can be reset to a clean default
  - User interface language can be switched at runtime
- Multiple configuration profiles, available through Menu application, allow to have all settings profile-dependent
- Existing content folder settings are imported from OpenRails

## Updates
- Game saves now use the native `FTSSAVE` format. Saves made with v1.6.2 are not migrated or listed in the Resume picker. Use v1.6.2 to reopen those saves, or start a new run in the current version.
- Recovery recording is on by default for supported new single-player Explore sessions. Disable it per profile in **Menu → Options → General**. Press **F5** in ActivityRunner to check recording status, and use **Resume / Replay… → Recovery (preview)** in Menu to open a recording. Manual saves remain independent.
- ActivityRunner now uses MemoryPack for recorded replay files, removing the replay compatibility blocker caused by the removal of `BinaryFormatter` in .NET 9 and later. Old BinaryFormatter `.replay` files are not imported. Compatible `.save` files can still be resumed without a replay; start a fresh run to record a new one. See [Game saves and manual replay](https://github.com/perpetualKid/FreeTrainSimulator/wiki/Content-Storage#game-saves-and-manual-replay).
- Toolbox
	- Lazy map startup restores regular docked tool windows with no map document open; automatic restoration or Open Route creates the map on demand. Startup messages appear in the status bar, and manual opening works even when automatic restoration is disabled.
	- Content folders and route lists are available before the map starts; choosing a route in the Routes pane opens it on demand.
	- Improve text readability for named track items by using fount outlining in contrast color
	- Track segments in Toolbox view are drawn narrower, giving better track overview, but can be changed in toolbox settings (requires reloading the current route if changed to become visible)
	- Track end nodes rendered narrower

## Bug Fixes

- Resume drops invalid train reservations before relinking signals and rejects detectable changes to the saved signal and track-circuit layout before applying that state. If the layout does not match, Resume asks you to use the original route version or start a new game. Ordinary saves do not contain a complete route fingerprint, so some same-count edits remain undetectable.
- Timetable Resume no longer restores a formed player train twice when it belongs to both the simulator and AI rosters.
- Timetable Resume restores the active turntable controller and keeps fully boarded cars in position as the bridge resumes rotating.
- Toolbox content folders remain selectable before loading a route, using stable folder and route identities in the startup browser.
- Container cranes now use the imported rail track reference when matching a wagon, preventing a crash when starting a transfer on a native route.
- Toolbox opens paths with uninitialized node collections in repair mode without crashing, retaining the empty-path diagnostic.
- Undocked Toolbox tool windows keep refreshing when routes or paths change, including the Path Editor list and Path Chart.
- Activity Runner cancels loading and waits for workers before disposing the game, preventing viewer initialization against disposed graphics and input resources when closing during loading.
- Fixing regression in Toolbox to also show invalid Paths (where path nodes are not on track)

## Maintenance

- Update to Monogame 3.8.6.1
- Removing support for contributed software
  - Contrib.ContentChecker
  - Contrib.DataCollector
  - Contrib.DataConverter
  - Contrib.DataValidator
  - Contrib.TrackViewer

## Known Issues

- Timetable saves made while a train was aboard a rotating turntable before bridge-relative car positions were recorded cannot be resumed in that state. Save before boarding or after clearing the table. Routes with ambiguous saved moving-table UIDs cannot safely restore those tables.

- Toolbox settings are stored with the current profile only, not copied when cloning profiles