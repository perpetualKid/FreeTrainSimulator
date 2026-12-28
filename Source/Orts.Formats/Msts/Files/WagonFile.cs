// COPYRIGHT 2013, 2015 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

using System.IO;

using Orts.Formats.Msts.Parsers;

namespace Orts.Formats.Msts.Files
{
    /// <summary>
    /// Work with wagon files
    /// </summary>
    public class WagonFile
    {
        public string Name { get; private set; }
        /// <summary>Explicit mass in kilograms, or null if absent or read in compatibility mode.</summary>
        public double? Mass { get; }

        public WagonFile(string fileName)
            : this(fileName, forImport: false)
        {
        }

        public static WagonFile ReadForImport(string fileName) => new WagonFile(fileName, forImport: true);

        private WagonFile(string fileName, bool forImport)
        {
            Name = Path.GetFileNameWithoutExtension(fileName);
            using (STFReader stf = new STFReader(fileName, useTree: false, forImport))
            {
                bool found = false;
                double? mass = null;
                stf.ParseFile(new STFReader.TokenProcessor[] {
                    new STFReader.TokenProcessor("wagon", () =>
                    {
                        if (forImport)
                        {
                            (string name, double? value) = ReadWagonBlock(stf);
                            Name = name ?? Name;
                            mass = value;
                            found = true;
                            return;
                        }
                        stf.ReadString();
                        stf.ParseBlock(new STFReader.TokenProcessor[] {
                            new STFReader.TokenProcessor("name", ()=>{ Name = stf.ReadStringBlock(null); }),
                        });
                    }),
                });
                if (forImport && !found)
                    throw stf.InvalidStfData("Expected a Wagon block.");
                Mass = mass;
            }
        }

        internal static void ReadVehicleBlockStart(STFReader stf, string record)
        {
            if (stf.ReadItem() != "(" || stf.EndOfBlock())
                throw stf.InvalidStfData($"Expected a nonempty {record} block.");
            string label = stf.ReadString();
            if (string.IsNullOrWhiteSpace(label) || label is "(" or ")")
                throw stf.InvalidStfData($"Expected a {record} label.");
        }

        internal static (string Name, double? Mass) ReadWagonBlock(STFReader stf)
        {
            ReadVehicleBlockStart(stf, "Wagon");
            string name = null;
            double? mass = null;
            stf.ParseBlock(new STFReader.TokenProcessor[] {
                new STFReader.TokenProcessor("name", () => name = stf.ReadStringBlock(null)),
                new STFReader.TokenProcessor("mass", () => mass = stf.ReadFloatBlock(STFReader.Units.Mass, 0)),
            });
            return (name, mass);
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
