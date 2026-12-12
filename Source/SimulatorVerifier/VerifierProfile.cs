using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class VerifierProfile
    {
        public static async Task<ProfileModel> ResolveAsync(string profileName, CancellationToken cancellationToken)
        {
            return profileName == null
                ? await ((ProfileModel)null).Current(cancellationToken).ConfigureAwait(false)
                : (await ((ProfileModel)null).RefreshProfiles(cancellationToken).ConfigureAwait(false)).FirstOrDefault(candidate => string.Equals(candidate.Name, profileName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Profile '{profileName}' was not found.");
        }
    }
}
