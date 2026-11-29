using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Simulator
{
    /// <summary>Runs native simulation cases with private caches and a redirected private model store.</summary>
    internal static class NativeTestIsolation
    {
        private const string contextName = "Tests.FreeTrainSimulator.NativeCase";

        public static bool IsNativeCaseContext => AssemblyLoadContext.GetLoadContext(typeof(NativeTestIsolation).Assembly)?.Name == contextName;

        public static Task<bool> InvokeAsync(Type testType, string methodName, object[] arguments, TestContext testContext, bool verifyCollection)
        {
            if (IsNativeCaseContext)
                return Task.FromResult(false);

            (WeakReference contextReference, string failure) = ExecuteAndUnload(testType, methodName, arguments, testContext);
            if (failure != null)
                Assert.Fail(failure);
            if (verifyCollection)
            {
                for (int attempt = 0; contextReference.IsAlive && attempt < 10; attempt++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
                Assert.IsFalse(contextReference.IsAlive, $"The isolated native case {methodName} retained its load context.");
            }
            return Task.FromResult(true);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (WeakReference ContextReference, string Failure) ExecuteAndUnload(Type testType, string methodName, object[] arguments, TestContext testContext)
        {
            NativeLoadContext context = new NativeLoadContext(testType.Assembly.Location);
            WeakReference reference = new WeakReference(context, trackResurrection: true);
            string failure = null;
            string contentRoot = Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeIsolation", Guid.NewGuid().ToString("N"));
            List<TraceListener> listeners = new List<TraceListener>();
            foreach (TraceListener listener in Trace.Listeners)
                listeners.Add(listener);
            Assembly assembly = null;
            Assembly models = null;
            Type isolatedType = null;
            Type parameterType = null;
            MethodInfo method = null;
            PropertyInfo contextProperty = null;
            ParameterInfo[] parameters = null;
            object test = null;
            object isolatedContext = null;
            object[] isolatedArguments = null;
            Task work = null;
            try
            {
                assembly = context.LoadFromAssemblyPath(testType.Assembly.Location);
                models = context.LoadFromAssemblyName(new AssemblyName("FreeTrainSimulator.Models"));
                models.GetType("FreeTrainSimulator.Models.Handler.ModelStore", throwOnError: true).GetMethod("RedirectContentRoot", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { contentRoot });
                Directory.CreateDirectory(contentRoot);
                isolatedType = assembly.GetType(testType.FullName, throwOnError: true);
                method = isolatedType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new MissingMethodException(isolatedType.FullName, methodName);
                parameters = method.GetParameters();
                if (parameters.Length != arguments.Length || (method.ReturnType != typeof(void) && !typeof(Task).IsAssignableFrom(method.ReturnType)))
                    throw new InvalidOperationException($"Unexpected isolated native case signature: {methodName}.");
                isolatedArguments = new object[arguments.Length];
                for (int index = 0; index < arguments.Length; index++)
                {
                    parameterType = parameters[index].ParameterType;
                    isolatedArguments[index] = parameterType.IsEnum
                        ? Enum.ToObject(parameterType, Convert.ToInt32(arguments[index], CultureInfo.InvariantCulture))
                        : arguments[index];
                }
                test = Activator.CreateInstance(isolatedType);
                contextProperty = isolatedType.GetProperty(nameof(TestContext));
                if (contextProperty != null && testContext != null)
                {
                    Dictionary<string, object> properties = new Dictionary<string, object>();
                    foreach (KeyValuePair<string, object> property in testContext.Properties)
                    {
                        if (property.Value is string)
                            properties.Add(property.Key, property.Value);
                    }
                    Action<string> writeLine = message => testContext.WriteLine(message);
                    isolatedContext = Activator.CreateInstance(assembly.GetType(typeof(IsolatedTestContext).FullName, throwOnError: true),
                        new object[] { properties, writeLine, testContext.CancellationToken });
                    contextProperty.SetValue(test, isolatedContext);
                }
                work = method.Invoke(test, isolatedArguments) as Task;
                // Leave all collectible call frames before returning to the GC verification caller.
                work?.GetAwaiter().GetResult();
            }
            catch (TargetInvocationException exception)
            {
                failure = (exception.InnerException ?? exception).ToString();
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException
                or TypeLoadException or MissingMethodException or InvalidOperationException or AssertFailedException
                || AssemblyLoadContext.GetLoadContext(exception.GetType().Assembly) == context)
            {
                failure = exception.ToString();
            }
            finally
            {
                (isolatedContext as IDisposable)?.Dispose();
                for (int index = Trace.Listeners.Count - 1; index >= 0; index--)
                {
                    TraceListener listener = Trace.Listeners[index];
                    if (!listeners.Contains(listener))
                    {
                        Trace.Listeners.RemoveAt(index);
                        listener.Dispose();
                    }
                }
                context.Unload();
                context = null;
                assembly = null;
                models = null;
                isolatedType = null;
                parameterType = null;
                method = null;
                contextProperty = null;
                parameters = null;
                test = null;
                isolatedContext = null;
                isolatedArguments = null;
                work = null;
                if (Directory.Exists(contentRoot))
                    Directory.Delete(contentRoot, true);
            }
            return (reference, failure);
        }

        private sealed class NativeLoadContext : AssemblyLoadContext
        {
            private readonly AssemblyDependencyResolver resolver;
            private readonly HashSet<string> runtimeAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public NativeLoadContext(string assemblyPath) : base(contextName, isCollectible: true)
            {
                resolver = new AssemblyDependencyResolver(assemblyPath);
                string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
                string sharedDirectory = Directory.GetParent(runtimeDirectory).Parent.FullName;
                string corePrefix = Path.Combine(sharedDirectory, "Microsoft.NETCore.App") + Path.DirectorySeparatorChar;
                string desktopPrefix = Path.Combine(sharedDirectory, "Microsoft.WindowsDesktop.App") + Path.DirectorySeparatorChar;
                string trustedPaths = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
                    ?? throw new InvalidOperationException("Trusted runtime assembly paths are required for native case isolation.");
                foreach (string path in trustedPaths.Split(Path.PathSeparator))
                {
                    if (path.StartsWith(corePrefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(desktopPrefix, StringComparison.OrdinalIgnoreCase))
                        runtimeAssemblies.Add(Path.GetFileNameWithoutExtension(path));
                }
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                if (runtimeAssemblies.Contains(assemblyName.Name))
                    return null;

                string assemblyPath = resolver.ResolveAssemblyToPath(assemblyName)
                    ?? throw new FileNotFoundException($"Private native-case dependency could not be resolved: {assemblyName.FullName}.");
                return LoadFromAssemblyPath(assemblyPath);
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                string libraryPath = resolver.ResolveUnmanagedDllToPath(unmanagedDllName)
                    ?? throw new DllNotFoundException($"Private native-case library could not be resolved: {unmanagedDllName}.");
                return LoadUnmanagedDllFromPath(libraryPath);
            }
        }
    }

    internal sealed class IsolatedTestContext : TestContext, IDisposable
    {
        private readonly Action<string> writeLine;
        public override IDictionary<string, object> Properties { get; }

        public IsolatedTestContext(Dictionary<string, object> properties, Action<string> writeLine, CancellationToken cancellationToken)
        {
            Properties = properties;
            this.writeLine = writeLine;
            CancellationTokenSource.Dispose();
            CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public override void AddResultFile(string fileName) => WriteLine(fileName);
        public override void Write(string message) => writeLine(message);
        public override void Write(string format, params object[] args) => writeLine(string.Format(CultureInfo.InvariantCulture, format, args));
        public override void WriteLine(string message) => writeLine(message);
        public override void WriteLine(string format, params object[] args) => Write(format, args);
        public override void DisplayMessage(MessageLevel messageLevel, string message) => writeLine(message);
        public void Dispose() => CancellationTokenSource.Dispose();
    }
}