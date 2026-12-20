# Support diagnostics

Use the Menu's log-folder button to open the runtime session root (`%AppData%\Free Train Simulator\Sessions` by default). Each application launch has a separate GUID-named folder containing `session.log` and, on a managed fatal error when writing is possible, `crash.txt`. Share the relevant log and crash report after reviewing them for personal paths or content names.

A simulator run with recovery recording enabled may also have journal and baseline files in the same folder. A diagnostics-only folder does not appear in Recover. Recover and Continue create a new runtime session; they do not append diagnostics to the source recording. Do not delete session folders containing recovery data you want to keep. Older logs in `Logs` are left untouched.

The profile logging level controls routine messages after settings load. Fatal reports are independent of that setting. New application diagnostics use `ILogger`; existing `System.Diagnostics.Trace` messages are forwarded to the session log.
