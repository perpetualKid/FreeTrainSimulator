using System.Collections.Generic;

using Orts.Formats.Msts.Parsers;

namespace Orts.Formats.Msts.Models
{
    public class WorkOrderWagons : List<WorkOrderWagon>
    {
        public uint UiD { get; private set; }

        internal WorkOrderWagons(STFReader stf)
        {
            stf.MustMatchBlockStart();
            // "Drop Off" Wagon_List sometimes lacks a Description attribute, so we create the wagon _before_ description
            // is parsed. 
            stf.ParseBlock(new STFReader.TokenProcessor[] {
                new STFReader.TokenProcessor("uid", ()=> { UiD = stf.ReadUIntBlock(null); }),
                new STFReader.TokenProcessor("sidingitem", ()=> { Add(new WorkOrderWagon(UiD, (int)(stf.ReadUIntBlock(null)))); }),
                new STFReader.TokenProcessor("description", ()=> { this[Count-1].Description = stf.ReadStringBlock(""); }),
            });
        }
    }

    /// <summary>
    /// Parses a wagon from the WagonList.
    /// Do not confuse with older class Wagon below, which parses TrainCfg from the *.con file.
    /// </summary>
    public class WorkOrderWagon
    {
        public uint UiD { get; private set; }
        public int SidingId { get; private set; }
        public string Description { get; internal set; } = "";   // Value assumed if property not found.

        public WorkOrderWagon(uint uid, int sidingId)
        {
            UiD = uid;
            SidingId = sidingId;
        }
    }

    public class TrainSet
    {
        public string Id { get; private set; }
        public string Name { get; private set; } = "Loose consist.";
        public int Serial { get; private set; } = 1;
        public MaxVelocity MaxVelocity { get; private set; }
        public float Durability { get; private set; } = 1.0f;   // Value assumed if attribute not found.
        public string TcsParametersFileName { get; private set; } = string.Empty;

#pragma warning disable CA1002 // Do not expose generic lists
        public List<Wagon> Wagons { get; } = new List<Wagon>();
#pragma warning restore CA1002 // Do not expose generic lists

        internal TrainSet(STFReader stf)
        {
            stf.MustMatchBlockStart();
            stf.ParseBlock(new STFReader.TokenProcessor[] {
                new STFReader.TokenProcessor("traincfg", ()=>{ ParseTrainConfig(stf); }),
            });
        }

        private void ParseTrainConfig(STFReader stf)
        {
            stf.MustMatchBlockStart();
            Id = Name = stf.ReadString();
            stf.ParseBlock(new STFReader.TokenProcessor[] {
                new STFReader.TokenProcessor("name", ()=>{ Name = stf.ReadStringBlock(null); }),
                new STFReader.TokenProcessor("serial", ()=>{ Serial = stf.ReadIntBlock(null); }),
                new STFReader.TokenProcessor("maxvelocity", ()=>{ MaxVelocity = new MaxVelocity(stf); }),
                new STFReader.TokenProcessor("nextwagonuid", ()=>{ _ = stf.ReadIntBlock(null); }),
                new STFReader.TokenProcessor("durability", ()=>{ Durability = stf.ReadFloatBlock(STFReader.Units.None, null); }),
                new STFReader.TokenProcessor("wagon", ()=>{ Wagons.Add(new Wagon(stf)); }),
                new STFReader.TokenProcessor("engine", ()=>{ Wagons.Add(new Wagon(stf)); }),
                new STFReader.TokenProcessor("ortseot", ()=>{ Wagons.Add(new Wagon(stf)); }),
                new STFReader.TokenProcessor("ortstraincontrolsystemparameters", () =>
                {
                    if (stf.ForImport)
                        stf.SkipOptionalBlock("ORTSTrainControlSystemParameters");
                    else
                        TcsParametersFileName = stf.ReadStringBlock(null);
                }),
            });
        }
    }

    public class Wagon
    {
        public string Folder { get; private set; }
        public string Name { get; private set; }
        public int UiD { get; private set; }
        /// <summary>Whether the entry supplied one usable UiD, including zero.</summary>
        public bool HasUiD { get; private set; }
        public bool IsEngine { get; private set; }
        public bool IsEOT { get; private set; }
        public bool Flip { get; private set; }
        public IList<LoadData> LoadDataList { get; private set; }

        internal Wagon(STFReader stf)
        {
            bool uidSeen = false;
            stf.MustMatchBlockStart();
            stf.ParseBlock(new STFReader.TokenProcessor[] {
                new STFReader.TokenProcessor("uid", () =>
                {
                    UiD = stf.ReadIntBlock(stf.ForImport ? -1 : null);
                    HasUiD = !uidSeen && UiD >= 0;
                    uidSeen = true;
                }),
                new STFReader.TokenProcessor("flip", ()=>{ stf.MustMatchBlockStart(); stf.MustMatchBlockEnd(); Flip = true; }),
                new STFReader.TokenProcessor("enginedata", () => { ReadReference(); IsEngine = true; }),
                new STFReader.TokenProcessor("wagondata", ReadReference),
                new STFReader.TokenProcessor("eotdata", ()=>{ stf.MustMatch("("); Name = stf.ReadString(); Folder = stf.ReadString(); stf.MustMatch(")"); IsEOT = true;  }),
                new STFReader.TokenProcessor("loaddata", ()=>
                {
                    if (stf.ForImport)
                    {
                        stf.SkipOptionalBlock("LoadData");
                        return;
                    }
                    stf.MustMatch("(");
                    LoadDataList ??= new List<LoadData>();
                    LoadDataList.Add(new LoadData(stf));
                }),
            });

            void ReadReference()
            {
                if (stf.ForImport && Name != null)
                    throw stf.InvalidStfData("Ambiguous vehicle reference in consist entry.");
                stf.MustMatchBlockStart();
                Name = stf.ReadVehicleReference();
                Folder = stf.ReadVehicleReference();
                stf.MustMatchBlockEnd();
            }
        }
    }
}
