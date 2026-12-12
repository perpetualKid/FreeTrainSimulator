using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Simulator
{
    internal sealed class IsolatedTestContext : TestContext, IDisposable
    {
        public override IDictionary<string, object> Properties { get; }

        public IsolatedTestContext(Dictionary<string, string> properties)
        {
            Properties = properties.ToDictionary(pair => pair.Key, pair => (object)pair.Value);
        }

        public override void AddResultFile(string fileName) => WriteLine(fileName);
        public override void Write(string message) => Console.Write(message);
        public override void Write(string format, params object[] args) => Write(string.Format(CultureInfo.InvariantCulture, format, args));
        public override void WriteLine(string message) => Console.WriteLine(message);
        public override void WriteLine(string format, params object[] args) => WriteLine(string.Format(CultureInfo.InvariantCulture, format, args));
        public override void DisplayMessage(MessageLevel messageLevel, string message) => WriteLine(message);
        public void Dispose() => CancellationTokenSource.Dispose();
    }
}