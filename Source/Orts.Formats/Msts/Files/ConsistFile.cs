// COPYRIGHT 2009, 2010, 2011, 2013 by the Open Rails project.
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


using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;

namespace Orts.Formats.Msts.Files
{
    /// <summary>
    /// Work with consist files
    /// </summary>
    public class ConsistFile
    {
        public string Name { get; private set; } // from the Name field or label field of the consist file
        public TrainSet Train { get; private set; }

        public ConsistFile(string fileName)
            : this(fileName, forImport: false)
        {
        }

        public static ConsistFile ReadForImport(string fileName) => new ConsistFile(fileName, forImport: true);

        private ConsistFile(string fileName, bool forImport)
        {
            using (STFReader stf = new STFReader(fileName, useTree: false, forImport))
            {
                stf.ParseFile(new STFReader.TokenProcessor[] {
                    new STFReader.TokenProcessor("train", ()=>{ Train = new TrainSet(stf); }),
                });
                if (forImport && (Train == null || Train.Wagons.Count == 0))
                    throw stf.InvalidStfData("Expected 'train' block with TrainCfg vehicle entries.");
            }
            Name = Train.Name;
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
