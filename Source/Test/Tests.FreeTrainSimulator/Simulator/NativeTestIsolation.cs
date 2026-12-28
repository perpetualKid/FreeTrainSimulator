using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Tests.FreeTrainSimulator.Commanding;

namespace Tests.FreeTrainSimulator.Simulator
{
    /// <summary>Runs each native case in a fresh process. Never unload native simulation dependencies in the test host.</summary>
    internal static class NativeTestIsolation
    {
        private const string workerSwitch = "--native-case";
        private const string requestFile = "request.json";
        private const string resultFile = "result.json";

        private sealed class CaseRequest
        {
            public required string Fixture { get; init; }
            public required Architecture Architecture { get; init; }
            public required string Method { get; init; }
            public required JsonElement[] Arguments { get; init; }
            public required Dictionary<string, string> Properties { get; init; }
        }

        public static bool IsWorkerProcess { get; private set; }

        public static Task<bool> InvokeAsync(Type testType, string methodName, object[] arguments, TestContext testContext) => InvokeSequenceAsync(testType, [(methodName, arguments)], testContext);

        public static async Task<bool> InvokeSequenceAsync(Type testType, (string Method, object[] Arguments)[] cases, TestContext testContext)
        {
            if (IsWorkerProcess)
                return false;

            CancellationToken token = testContext.CancellationToken;
            token.ThrowIfCancellationRequested();
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-");
            try
            {
                foreach ((string methodName, object[] arguments) in cases)
                {
                    await InvokeCaseAsync(directory.FullName, testType, methodName, arguments, testContext).ConfigureAwait(false);
                }
                return true;
            }
            finally
            {
                try
                {
                    directory.Delete(recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    testContext.WriteLine($"Could not remove native case directory {directory.FullName}: {exception.Message}");
                }
            }
        }

        private static async Task InvokeCaseAsync(string directory, Type testType, string methodName, object[] arguments, TestContext testContext)
        {
            CancellationToken token = testContext.CancellationToken;
            CaseRequest request = new CaseRequest
            {
                Fixture = testType.FullName,
                Architecture = RuntimeInformation.ProcessArchitecture,
                Method = methodName,
                Arguments = arguments.Select(value => JsonSerializer.SerializeToElement(value)).ToArray(),
                Properties = testContext.Properties.Where(pair => pair.Value is string).ToDictionary(pair => pair.Key, pair => (string)pair.Value),
            };
            string path = Path.Combine(directory, resultFile);
            File.Delete(path);
            await File.WriteAllTextAsync(Path.Combine(directory, requestFile), JsonSerializer.Serialize(request), token).ConfigureAwait(false);
            ProcessStartInfo start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add(typeof(NativeTestIsolation).Assembly.Location);
            start.ArgumentList.Add(workerSwitch);
            start.ArgumentList.Add(directory);
            start.Environment[RuntimeInfo.UserDataFolderEnvironmentVariable] = Path.Combine(directory, "UserData");
            if (testType == typeof(ImportedNativeExploreTests))
                start.Environment.Remove(ImportedNativeExploreTests.FixtureEnvironmentVariable);

            using (Process worker = Process.Start(start))
            {
                using (CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(3));
                    Task stdout = ForwardOutputAsync(worker.StandardOutput, testContext, deadline.Token);
                    Task<string> stderr = worker.StandardError.ReadToEndAsync(deadline.Token);
                    try
                    {
                        await worker.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                        await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!worker.HasExited)
                            worker.Kill(entireProcessTree: true);
                        await worker.WaitForExitAsync().ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException($"Native case {methodName} exceeded its three-minute deadline.");
                    }
                    string errors = await stderr.ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(errors))
                        testContext.WriteLine(errors);
                    if (worker.ExitCode != 0 && testType == typeof(ImportedNativeExploreTests))
                        testContext.WriteLine(ImportedNativeExploreTests.EvidencePrefix + JsonSerializer.Serialize(new { status = "failed", phase = "worker", method = methodName, exitCode = worker.ExitCode }));
                    Assert.AreEqual(0, worker.ExitCode, $"Native case {methodName} exited with 0x{worker.ExitCode:X8}. {errors}");
                }
            }

            // A zero exit without a result must not silently pass (e.g. launching the SDK's empty test entry point).
            Dictionary<string, double> metrics = JsonSerializer.Deserialize<Dictionary<string, double>>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false))
                ?? throw new InvalidDataException($"No result from native case {methodName}.");
            Dictionary<string, double> destination = arguments.OfType<Dictionary<string, double>>().SingleOrDefault();
            if (destination != null)
            {
                foreach (KeyValuePair<string, double> metric in metrics)
                    destination.Add(metric.Key, metric.Value);
            }
        }

        private static async Task ForwardOutputAsync(StreamReader stream, TestContext context, CancellationToken token)
        {
            while (await stream.ReadLineAsync(token).ConfigureAwait(false) is string line)
            {
                lock (context)
                    context.WriteLine(line);
            }
        }

        private static async Task<int> Main(string[] args)
        {
            if (args.Length != 2 || args[0] != workerSwitch)
                return 2;

            IsWorkerProcess = true;
            try
            {
                CaseRequest request = JsonSerializer.Deserialize<CaseRequest>(await File.ReadAllTextAsync(Path.Combine(args[1], requestFile)).ConfigureAwait(false));
                if (request.Architecture != RuntimeInformation.ProcessArchitecture)
                    throw new InvalidOperationException($"Native worker architecture {RuntimeInformation.ProcessArchitecture} does not match testhost {request.Architecture}.");
                Type fixture = request.Fixture == typeof(CabControlCommandingTests).FullName ? typeof(CabControlCommandingTests)
                    : request.Fixture == typeof(NativeReplaySchedulerTests).FullName ? typeof(NativeReplaySchedulerTests)
                    : request.Fixture == typeof(TimetablePathCacheTests).FullName ? typeof(TimetablePathCacheTests)
                    : request.Fixture == typeof(Runtime.RuntimeDataResolverTests).FullName ? typeof(Runtime.RuntimeDataResolverTests)
                    : request.Fixture == typeof(ImportedNativeExploreTests).FullName ? typeof(ImportedNativeExploreTests)
                    : throw new InvalidDataException($"Unknown native fixture: {request.Fixture}.");
                bool internalCase = (fixture == typeof(Runtime.RuntimeDataResolverTests) && request.Method is nameof(Runtime.RuntimeDataResolverTests.ReplayCapturedExploreAsync)
                    or nameof(Runtime.RuntimeDataResolverTests.RunAuthoredFormationAsync) or nameof(Runtime.RuntimeDataResolverTests.RunImportedFormationAsync)) ||
                    (fixture == typeof(ImportedNativeExploreTests) && request.Method is nameof(ImportedNativeExploreTests.ImportAsync) or nameof(ImportedNativeExploreTests.DriveAsync));
                BindingFlags visibility = internalCase ? BindingFlags.Public | BindingFlags.NonPublic : BindingFlags.Public;
                MethodInfo method = fixture.GetMethod(request.Method, visibility | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (method == null || (!internalCase && !method.IsDefined(typeof(TestMethodAttribute)) &&
                    !(fixture == typeof(NativeReplaySchedulerTests) && method.Name == nameof(NativeReplaySchedulerTests.RunPhysicsScenarioAsync))))
                    throw new MissingMethodException(fixture.FullName, request.Method);
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != request.Arguments.Length || (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task)))
                    throw new InvalidDataException($"Unexpected native case signature: {request.Method}.");
                object[] values = parameters.Select((parameter, index) => request.Arguments[index].Deserialize(parameter.ParameterType)).ToArray();
                using (IsolatedTestContext context = new IsolatedTestContext(request.Properties))
                {
                    TestEnvironment.InitializeContentRoot(Path.Combine(args[1], "Models"));
                    object test = Activator.CreateInstance(fixture);
                    fixture.GetProperty(nameof(TestContext)).SetValue(test, context);
                    if (method.Invoke(test, values) is Task work)
                        await work.ConfigureAwait(false);
                }
                await File.WriteAllTextAsync(Path.Combine(args[1], resultFile), JsonSerializer.Serialize(values.OfType<Dictionary<string, double>>().SingleOrDefault() ?? new Dictionary<string, double>())).ConfigureAwait(false);
                return 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await Console.Error.WriteLineAsync(exception.ToString()).ConfigureAwait(false);
                return 1;
            }
        }
    }
}