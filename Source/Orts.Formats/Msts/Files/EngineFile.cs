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
        /// <summary>Explicit mass in kilograms from the common Wagon block, or null if absent or read in compatibility mode.</summary>
        public double? Mass { get; }
        /// <summary>Explicit maximum tractive force in newtons, or null if absent or read in compatibility mode.</summary>
        public double? MaxForce { get; private set; }

        public EngineFile(string fileName)
            : this(fileName, forImport: false)
        {
        }

        public static EngineFile ReadForImport(string fileName) => new EngineFile(fileName, forImport: true);

        private EngineFile(string fileName, bool forImport)
        {
            Name = Path.GetFileNameWithoutExtension(fileName);
            using (STFReader stf = new STFReader(fileName, useTree: false, forImport))
            {
                if (forImport)
                {
                    bool wagonFound = false;
                    bool engineFound = false;
                    double? mass = null;
                    stf.ParseFile(new STFReader.TokenProcessor[] {
                        new STFReader.TokenProcessor("wagon", () =>
                        {
                            mass = WagonFile.ReadWagonBlock(stf).Mass;
                            wagonFound = true;
                        }),
                        new STFReader.TokenProcessor("engine", () =>
                        {
                            WagonFile.ReadVehicleBlockStart(stf, "Engine");
                            engineFound = true;
                            stf.ParseBlock(new STFReader.TokenProcessor[] {
                                new STFReader.TokenProcessor("name", () => Name = stf.ReadStringBlock(null)),
                                new STFReader.TokenProcessor("description", () => Description = stf.ReadStringBlock(null)),
                                new STFReader.TokenProcessor("cabview", () => CabViewFile = stf.ReadStringBlock(null)),
                                new STFReader.TokenProcessor("maxforce", () => MaxForce = stf.ReadFloatBlock(STFReader.Units.Force, 0)),
                            });
                        }),
                    });
                    if (!wagonFound || !engineFound)
                        throw stf.InvalidStfData("Expected Wagon and Engine blocks.");
                    Mass = mass;
                    return;
                }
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

        public override string ToString()
        {
            return Name;
        }
    }
}
