# FTS implementation notes for the MSTS track database

The format schema, MSTS domain knowledge, compatibility evidence, and import behavior are documented in the wiki's [Track Database (`.tdb`)](https://github.com/perpetualKid/FreeTrainSimulator/wiki/MSTS-Track-Database) and [Track Sections (`tsection.dat`)](https://github.com/perpetualKid/FreeTrainSimulator/wiki/MSTS-Track-Sections) pages.

## FTS invariant

Each source track item must produce one imported item at the same index: `TrackItemIndex == array position`. TDB references and platform/siding linking depend on this identity.

## Rail traversal on grades

Rail travellers apply the stored section pitch, yaw, and roll to the section template when placing wheelsets on a grade. Each section starts at its own TDB position; traversal does not smooth discrepancies between adjacent sections or between the TDB and rendered rails. Imported endpoints still represent plan geometry. Authored path anchors resolve against that geometry before the traveller is placed on the rail. Track offsets and the native cache layout are unchanged.

## Signal placement

Signal and route speedpost travellers use a 2.5 m proximity limit on their specified vector node, rather than the general traveller default of 1 m. The distance comparison remains strict; this does not restore the legacy nearest-endpoint fallback. Queries that supply elevation use the placed rail geometry. Runtime-created speedposts retain their existing 1 m node-discovery step.

A route speedpost that cannot be placed is logged and indexed as unavailable (`-1`), never as the previously added signal. This prevents a stale reference after signal-head merging and list compaction. Route-load validation must check placement warnings as well as successful startup: a skipped speedpost means a missing restriction.

## Saved route and circuit state

FTS snapshots own their copies of route waiting points and loop ends, signal routing and locks, train and circuit deadlock collections, and mutable timetable lists such as pending attaches, pickups, and storage claims. Capture must detach nested mutable values before background publication, and each restore must give the runtime its own mutable copies. These ownership rules do not change the saved field formats. See [Game saves and manual replay](https://github.com/perpetualKid/FreeTrainSimulator/wiki/Content-Storage#game-saves-and-manual-replay).

## Known gap

[`ConvertTrackItems`](../../FreeTrainSimulator.Models.Imported/ImportHandler/TrainSimulator/TrackModelImportHandler.cs#L257) can skip adding an output for an item with no location owned by a non-vector node ([line 298](../../FreeTrainSimulator.Models.Imported/ImportHandler/TrainSimulator/TrackModelImportHandler.cs#L298)) and for an unsupported item type ([line 468](../../FreeTrainSimulator.Models.Imported/ImportHandler/TrainSimulator/TrackModelImportHandler.cs#L468)). Either skip shifts later items out of alignment; pair-linking can then overwrite the wrong item or fail. The first branch's comment says it should add an empty placeholder, but does not.

## Review hook

When changing the importer, preserve one output entry per source item. Test that array length and each `TrackItemIndex` remain aligned, including later references or platform/siding links after an unsupported or unrecoverable item. Keep broader MSTS claims and format details on the wiki, scoped to their evidence and producer/version.
