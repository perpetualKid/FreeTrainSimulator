# Free Train Simulator Verifier

This is an on-demand local developer tool. It verifies saved replay results and retained command-journal recovery without launching ActivityRunner.

From the repository root, build the local package with `dotnet msbuild Source\SimulatorVerifier\SimulatorVerifier.csproj /t:PackLocalTool /p:Configuration=Release /restore`, then install it with `dotnet tool install --tool-path artifacts\tools\SimulatorVerifier --add-source artifacts\SimulatorVerifier --prerelease FreeTrainSimulator.SimulatorVerifier.Tool`.

Run `fts-verify --help` for commands. Use `--data-root` when verification must be isolated from the normal user-data store. No feed or global installation is required.

The journal-recovery subprocess smoke test is opt-in. From the repository root in PowerShell, point it at the installed shim (or at an explicitly built `SimulatorVerifier.exe`):

```powershell
$env:FTS_VERIFIER_EXECUTABLE = (Resolve-Path .\artifacts\tools\SimulatorVerifier\fts-verify.exe).Path
dotnet test Source\Test\Tests.FreeTrainSimulator\Tests.FreeTrainSimulator.csproj --filter 'FullyQualifiedName~SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync'
Remove-Item Env:\FTS_VERIFIER_EXECUTABLE
```

The smoke uses disposable synthetic content and checks a matching recovery, a wrong brake expectation, and a torn tail. It also checks save comparison with a matching replay, a saved duration inconsistent with the replay endpoint, and a malformed save. It does not validate ActivityRunner's viewer, recovery warning, or live-control handoff. The retired `Source\Contrib\SimulatorTester` remains as historical source only and is not a supported build target.
