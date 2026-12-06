# Free Train Simulator Verifier

This is an on-demand local developer tool. It verifies saved replay results and retained command-journal recovery without launching ActivityRunner.

For day-to-day development, build the project and run `SimulatorVerifier.exe` directly. After a Debug build, from the repository root in PowerShell:

```powershell
& .\Source\SimulatorVerifier\bin\Debug\net10.0-windows\SimulatorVerifier.exe --help
```

To try the packaged artifact without installing it:

```powershell
dotnet msbuild Source\SimulatorVerifier\SimulatorVerifier.csproj /t:PackLocalTool /p:Configuration=Release /restore
dotnet tool exec FreeTrainSimulator.SimulatorVerifier.Tool --source .\artifacts\SimulatorVerifier --prerelease -- --help
```

`dotnet tool exec` takes the package ID. The standalone `--` passes the remaining arguments to the verifier. To select a specific development package, specify `FreeTrainSimulator.SimulatorVerifier.Tool@<version>` instead of using `--prerelease`. If a rebuild reused a cached version, run the built executable or pack with `/p:LocalToolPackageVersion=<unused-version>` and select that version explicitly.

For repeated use, optionally run `dotnet tool install --tool-path artifacts\tools\SimulatorVerifier --source artifacts\SimulatorVerifier --prerelease FreeTrainSimulator.SimulatorVerifier.Tool`. The package declares `fts-verify` as its command name, so .NET generates `fts-verify.exe` in that directory. It is not a shell alias or wrapper and is not needed for either workflow above. No feed, global installation, or `PATH` change is required.

Use `--data-root` when verification must be isolated from the normal user-data store.

`verify-journal` accepts a file, a folder, or a 32-character recovery session GUID without hyphens. A bare ID is looked up under `Recovery` in the selected FTS user-data root.

Use `inspect-journal` with the same input to see the actual cutoff, train-brake value, and torn-tail status without supplying expectations. It uses ActivityRunner's 10-second recovery margin by default; pass `--margin` to override it. Use `verify-journal` for checks against a known baseline.

The journal-recovery subprocess smoke test is opt-in. From the repository root in PowerShell, point it at the installed shim (or at an explicitly built `SimulatorVerifier.exe`):

```powershell
dotnet test .\Source\Test\Tests.FreeTrainSimulator\Tests.FreeTrainSimulator.csproj --filter 'FullyQualifiedName~SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync' --environment "FTS_VERIFIER_EXECUTABLE=$PWD\artifacts\tools\SimulatorVerifier\fts-verify.exe"
```

The smoke uses disposable synthetic content and checks a matching recovery, a wrong brake expectation, and a torn tail. It also checks save comparison with a matching replay, a saved duration inconsistent with the replay endpoint, and a malformed save. It does not validate ActivityRunner's viewer, recovery warning, or live-control handoff. The retired `Source\Contrib\SimulatorTester` remains as historical source only and is not a supported build target.
