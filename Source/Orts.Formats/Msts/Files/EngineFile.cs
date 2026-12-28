// COPYRIGHT 2013 by the Open Rails project.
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
    /// Work with engine files
    /// </summary>
    public class EngineFile
    {
        public string Name { get; private set; }
        public string Description { get; private set; }
        public string CabViewFile { get; private set; }

        public EngineFile(string fileName)
        {
            Name = Path.GetFileNameWithoutExtension(fileName);
            using (STFReader stf = new STFReader(fileName, useTree: false))
            {
                stf.ParseFile(new STFReader.TokenProcessor[] {
                    new STFReader.TokenProcessor("engine", ()=>{
                        stf.ReadString();
                        stf.ParseBlock(new STFReader.TokenProcessor[] {
                            new STFReader.TokenProcessor("name", ()=>{ Name = stf.ReadStringBlock(null); }),
                            new STFReader.TokenProcessor("description", ()=>{ Description = stf.ReadStringBlock(null); }),
                            new STFReader.TokenProcessor("cabview", ()=>{ CabViewFile = stf.ReadStringBlock(null); }),
                        });
                    }),
                });
            }
        }

        /// <summary>Reads declared mass in kilograms, maximum force in newtons, and both source types for native import.</summary>
        public static (double? Mass, double? MaxForce, string WagonType, string EngineType) ReadForImport(string fileName)
        {
            using (STFReader stf = new STFReader(fileName, useTree: false, forImport: true))
            {
                bool wagonFound = false;
                bool engineFound = false;
                double? mass = null;
                double? maxForce = null;
                string wagonType = null;
                string engineType = null;
                stf.ParseFile(new STFReader.TokenProcessor[] {
                    new STFReader.TokenProcessor("wagon", () =>
                    {
                        (mass, wagonType) = WagonFile.ReadWagonBlock(stf);
                        wagonFound = true;
                    }),
                    new STFReader.TokenProcessor("engine", () =>
                    {
                        WagonFile.ReadVehicleBlockStart(stf, "Engine");
                        engineFound = true;
                        stf.ParseBlock(new STFReader.TokenProcessor[] {
                            new STFReader.TokenProcessor("name", () => _ = stf.ReadStringBlock(null)),
                            new STFReader.TokenProcessor("description", () => _ = stf.ReadStringBlock(null)),
                            new STFReader.TokenProcessor("cabview", () => _ = stf.ReadStringBlock(null)),
                            new STFReader.TokenProcessor("type", () => engineType = WagonFile.ReadOptionalType(stf)),
                            new STFReader.TokenProcessor("maxforce", () => maxForce = stf.ReadFloatBlock(STFReader.Units.Force, 0)),
                        });
                    }),
                });
                if (!wagonFound || !engineFound)
                    throw stf.InvalidStfData("Expected Wagon and Engine blocks.");

                return (mass, maxForce, wagonType, engineType);
            }
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
