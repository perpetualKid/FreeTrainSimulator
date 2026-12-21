using System;
using System.Linq;
using System.Reflection;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Base;

using MemoryPack;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Settings
{
    /// <summary>
    /// Abstract base record for all profile settings models, providing common logging
    /// and parent-hierarchy support. Derived types store user preferences and configuration
    /// that are serialized per-profile using MemoryPack.
    /// </summary>
    public abstract record ProfileSettingsModelBase : ModelBase
    {
        [MemoryPackIgnore]
        public override ProfileSettingsModelBase Parent => _parent as ProfileSettingsModelBase;

        protected ProfileSettingsModelBase() : base()
        { }

        protected ProfileSettingsModelBase(string name, ProfileSettingsModelBase parent) : base(name, parent)
        { }

        /// <summary>
        /// Writes all public instance properties of this settings model to the diagnostic trace output,
        /// masking the current user name for privacy.
        /// </summary>
        public void Log()
        {
            ILogger logger = ApplicationSession.GetLogger(typeof(ProfileSettingsModelBase));
            if (!logger.IsEnabled(LogLevel.Trace))
                return;

            string modelTypeName = GetType().Name.Replace("Model", string.Empty, StringComparison.OrdinalIgnoreCase);
            ModelDiagnostics.LogSettingsLine(logger, modelTypeName);
            string headingUnderline = new string('=', modelTypeName.Length);
            ModelDiagnostics.LogSettingsLine(logger, headingUnderline);
            PropertyInfo[] properties = GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);

            foreach (PropertyInfo property in properties.OrderBy(p => p.Name))
            {
                if (string.Equals(property.Name, "Parent", StringComparison.OrdinalIgnoreCase))
                    continue;
                dynamic value = property.GetValue(this, null);

                if (property.PropertyType == typeof(int[]))  //int array
                {
                    value = string.Join(",", (int[])value);
                }
                else if (property.PropertyType == typeof(string[]))  //string array
                {
                    value = string.Join(", ", (string[])value);
                }
                else if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(EnumArray<,>).GetGenericTypeDefinition())
                {
                    value = value.ToString();
                }
                string line = $"{property.Name[..Math.Min(30, property.Name.Length)],-30} = {value?.ToString().Replace(Environment.UserName, "********") ?? "<null>"}";
                ModelDiagnostics.LogSettingsLine(logger, line);
            }
            ModelDiagnostics.LogSettingsLine(logger, FormatStrings.Markers.SeparatorLine);
        }
    }
}
