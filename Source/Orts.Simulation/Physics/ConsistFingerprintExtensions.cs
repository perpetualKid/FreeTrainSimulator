using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Physics
{
    internal static class ConsistFingerprintExtensions
    {
        /// <summary>Hashes ordered car identities and caller-specific state, or returns null for an unidentified consist.</summary>
        internal static string GetConsistFingerprint(this Train train, Func<TrainCar, string> getStockPath,
            bool requireCarOwnership, Action<BinaryWriter, TrainCar> writeCarState)
        {
            HashSet<string> ids = new(StringComparer.Ordinal);
            using (MemoryStream stream = new())
            {
                using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
                {
                    foreach (TrainCar car in train.Cars)
                    {
                        if ((requireCarOwnership && !ReferenceEquals(car.Train, train)) || string.IsNullOrWhiteSpace(car.CarID)
                            || !ids.Add(car.CarID) || string.IsNullOrWhiteSpace(car.WagFilePath))
                            return null;

                        writer.Write(car.CarID);
                        writer.Write(getStockPath(car));
                        writer.Write(car.Flipped);
                        writeCarState(writer, car);
                    }
                }

                return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
            }
        }
    }
}