using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView.Shapes;
using FreeTrainSimulator.Graphics.Xna;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.Xna.Framework;

using static FreeTrainSimulator.Graphics.MapView.Widgets.MapWidgetDiagnostics;

namespace FreeTrainSimulator.Graphics.MapView.Widgets
{
    #region TrackItemBase
    internal abstract record TrackItemWidget : Runtime.Track.TrackItemBase, IDrawable<PointPrimitive>, INameValueInformationProvider
    {
        private InformationDictionary debugInformation;
        private protected static System.Drawing.Font font;
        internal protected readonly int TrackItemId;

        public virtual InformationDictionary DetailInfo
        {
            get
            {
                if (debugInformation == null)
                {
                    InformationDictionary details = new InformationDictionary
                    {
                        ["Item Index"] = TrackItemId.ToString(CultureInfo.InvariantCulture),
                    };
                    AddInfoDetails(details);
                    debugInformation = details;
                }
                return debugInformation;
            }
        }

        protected abstract void AddInfoDetails(InformationDictionary infoHolder);

        public Dictionary<string, FormatOption> FormattingOptions { get; }

        public abstract void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1);

        public TrackItemWidget(Models.Track.TrackItemBase source) : base(source.Location)
        {
            Size = 3;
            TrackItemId = source.TrackItemIndex;
        }

        // Record copies must populate their own details rather than sharing the source's lazy cache.
        protected TrackItemWidget(TrackItemWidget source) : base(source)
        {
            TrackItemId = source.TrackItemId;
            FormattingOptions = source.FormattingOptions;
        }

        internal static void SetFont(System.Drawing.Font font)
        {
            TrackItemWidget.font = font;
        }

        public static ImmutableArray<TrackItemWidget> CreateRoadItems(TrackDatabase trackDatabase)
        {
            List<TrackItemWidget> result = new List<TrackItemWidget>();
            if (trackDatabase?.TrackItems == null)
                return result.ToImmutableArray();

            foreach (Models.Track.TrackItemBase trackItem in trackDatabase.TrackItems)
            {
                switch (trackItem)
                {
                    case Models.Track.RoadLevelCrossingTrackItem roadLevelCrossingItem:
                        result.Add(new LevelCrossingTrackItem(roadLevelCrossingItem));
                        break;
                    case Models.Track.CarSpawnerTrackItem carSpawner:
                        result.Add(new CarSpawnerTrackItem(carSpawner));
                        break;
                    case Models.Track.EmptyTrackItem emptyItem:
                        result.Add(new EmptyTrackItem(emptyItem));
                        break;
                    default:
                        LogUnsupportedTrackItemType(ApplicationSession.GetLogger(typeof(TrackItemWidget)), trackItem.GetType().Name, TrackDataBaseType.Road);
                        break;
                }
            }

            return result.ToImmutableArray();
        }

        public static ImmutableArray<TrackItemWidget> CreateTrackItems(TrackDatabase trackDatabase, TrackWorld trackWorld)
        {
            List<TrackItemWidget> result = new List<TrackItemWidget>();
            if (trackDatabase?.TrackItems == null)
                return result.ToImmutableArray();

            foreach (Models.Track.TrackItemBase trackItem in trackDatabase.TrackItems)
            {
                if (trackItem.Location == WorldLocation.None)
                    continue;

                switch (trackItem)
                {
                    case Models.Track.SidingTrackItem sidingItem:
                        result.Add(new SidingTrackItem(sidingItem, trackDatabase));
                        break;
                    case Models.Track.PlatformTrackItem platformItem:
                        result.Add(new PlatformTrackItem(platformItem, trackDatabase));
                        break;
                    case Models.Track.MilepostTrackItem milePostItem:
                        result.Add(new MilePostTrackItem(milePostItem, ResolveSectionGeometry(trackWorld, milePostItem)));
                        break;
                    case Models.Track.SpeedpostTrackItem speedPostItem:
                        result.Add(new SpeedPostTrackItem(speedPostItem, ResolveSectionGeometry(trackWorld, speedPostItem)));
                        break;
                    case Models.Track.HazardTrackItem hazardItem:
                        result.Add(new HazardTrackItem(hazardItem));
                        break;
                    case Models.Track.PickupTrackItem pickupItem:
                        result.Add(new PickupTrackItem(pickupItem));
                        break;
                    case Models.Track.LevelCrossingTrackItem levelCrossingItem:
                        result.Add(new LevelCrossingTrackItem(levelCrossingItem));
                        break;
                    case Models.Track.RoadLevelCrossingTrackItem roadLevelCrossingItem: // road level crossings are not really useful and no route seems to contain them, but we'll just treat them as LevelCrossings
                        result.Add(new LevelCrossingTrackItem(roadLevelCrossingItem));
                        break;
                    case Models.Track.SoundRegionTrackItem soundRegionItem:
                        result.Add(new SoundRegionTrackItem(soundRegionItem));
                        break;
                    case Models.Track.SignalTrackItem signalItem:
                        result.Add(new SignalTrackItem(signalItem, ResolveSectionGeometry(trackWorld, signalItem), signalItem.NormalSignal));
                        break;
                    case Models.Track.CrossoverTrackItem crossOverItem:
                        result.Add(new CrossOverTrackItem(crossOverItem));
                        break;
                    case Models.Track.CarSpawnerTrackItem carSpawner:
                        result.Add(new CarSpawnerTrackItem(carSpawner));
                        break;
                    case Models.Track.EmptyTrackItem emptyItem:
                        result.Add(new EmptyTrackItem(emptyItem));
                        break;
                    default:
                        LogUnsupportedTrackItemType(ApplicationSession.GetLogger(typeof(TrackItemWidget)), trackItem.GetType().Name, TrackDataBaseType.Rail);
                        break;
                }
            }
            return result.ToImmutableArray();
        }

        private static SectionGeometry ResolveSectionGeometry(TrackWorld trackWorld, Models.Track.TrackItemBase trackItem)
        {
            if (trackWorld.TrackNodeByIndex(trackItem.NodeIndex) is VectorNode vectorNode)
            {
                VectorSectionNode section = trackWorld.SectionAt(vectorNode, trackItem.Location);
                if (section != null && trackWorld.SectionGeometry.TryGetValue(section, out SectionGeometry geometry))
                    return geometry;
            }
            return null;
        }
    }
    #endregion

    #region CrossOverTrackItem
    internal record CrossOverTrackItem : TrackItemWidget
    {
        public CrossOverTrackItem(Models.Track.CrossoverTrackItem source) : base(source)
        {
            Size = 4f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            Color drawColor = WidgetDrawingOptions<CrossOverTrackItem>.Colors[colorVariation];
            scaleFactor *= WidgetDrawingOptions<JunctionNode>.ScaleFactor;

            renderer.DrawTexture(renderer.Scale > 4 ? BasicTextureType.Ring : BasicTextureType.RingBold, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), drawColor);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "CrossOver";
        }
    }

    #endregion

    #region CarSpawnerTrackItem
    internal record CarSpawnerTrackItem : TrackItemWidget
    {
        public CarSpawnerTrackItem(Models.Track.CarSpawnerTrackItem source) : base(source)
        {
            Size = 5f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            renderer.DrawTexture(BasicTextureType.CarSpawner, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }
        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Car Spawner";
        }
    }

    #endregion

    #region EmptyTrackItem
    internal record EmptyTrackItem : TrackItemWidget
    {
        public EmptyTrackItem(Models.Track.EmptyTrackItem source) : base(source)
        {
            Size = 5f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            Color drawColor = Color.Red;
            renderer.DrawTexture(BasicTextureType.RingCrossed, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), drawColor);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Empty";
        }
    }

    #endregion

    #region SidingTrackItem
    internal record SidingTrackItem : TrackItemWidget
    {
        internal readonly string SidingName;
        internal readonly int LinkedId;

        internal VectorNode VectorNode;

        public SidingTrackItem(Models.Track.SidingTrackItem source, TrackDatabase trackDatabase) : base(source)
        {
            VectorNode = trackDatabase.VectorNodes[source.NodeIndex];
            SidingName = source.SidingName;
            LinkedId = source.LinkedSidingItem;
            Size = 5f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            Color drawColor = WidgetDrawingOptions<SidingTrackItem>.Colors[colorVariation];
            OutlineRenderOptions outlineRenderOptions = WidgetDrawingOptions<SidingTrackItem>.OutlineRenderOptions;
            renderer.DrawTexture(BasicTextureType.Disc, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), drawColor);
            renderer.DrawText(in Location, drawColor, SidingName, font, Vector2.One, 0, HorizontalAlignment.Left, VerticalAlignment.Top, outlineRenderOptions);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Siding";
            infoHolder["Name"] = SidingName;
            infoHolder["Linked Id"] = LinkedId.ToString(CultureInfo.InvariantCulture);
        }
    }
    #endregion

    #region PlatformTrackItem
    internal record PlatformTrackItem : TrackItemWidget
    {
        internal readonly string PlatformName;
        internal readonly string StationName;
        internal readonly int LinkedId;

        internal VectorNode VectorNode;

        public PlatformTrackItem(Models.Track.PlatformTrackItem source, TrackDatabase trackDatabase) :
            base(source)
        {
            VectorNode = trackDatabase.VectorNodes[source.NodeIndex];
            PlatformName = source.PlatformName;
            StationName = source.StationName;
            LinkedId = source.LinkedPlatformItem;
            Size = 7f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            Color drawColor = WidgetDrawingOptions<PlatformTrackItem>.Colors[colorVariation];
            OutlineRenderOptions outlineRenderOptions = WidgetDrawingOptions<PlatformTrackItem>.OutlineRenderOptions;
            renderer.DrawTexture(BasicTextureType.Platform, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), drawColor);
            renderer.DrawText(Location, drawColor, PlatformName, font, Vector2.One, 0, HorizontalAlignment.Left, VerticalAlignment.Top, outlineRenderOptions);
            renderer.DrawText(Location, drawColor, StationName, font, Vector2.One, 0, HorizontalAlignment.Left, VerticalAlignment.Bottom, outlineRenderOptions);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Platform";
            infoHolder["Name"] = PlatformName;
            infoHolder["Station"] = StationName;
            infoHolder["Linked Id"] = LinkedId.ToString(CultureInfo.InvariantCulture);
        }
    }
    #endregion

    #region SpeedPostTrackItem
    internal record SpeedPostTrackItem : TrackItemWidget
    {
        private readonly string speed;
        private readonly float angle;
        private readonly PointD textLocation;

        public SpeedPostTrackItem(Models.Track.SpeedpostTrackItem source, SectionGeometry sectionGeometry) : base(source)
        {
            speed = source.ToString();
            if (sectionGeometry != null)
            {
                angle = sectionGeometry.DirectionAt(source.Location);
                bool reverse = Math.Abs(angle + source.Angle) > MathHelper.PiOver2;

                angle += reverse ? -MathHelper.PiOver2 : MathHelper.PiOver2;
            }
            textLocation = Location + (new PointD(1f* (float)Math.Cos(angle), -1*(float)Math.Sin(angle)));
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            Size = renderer.Scale switch
            {
                double i when i < 0.5 => 30,
                double i when i < 0.75 => 15,
                double i when i < 1 => 12,
                double i when i < 5 => 8,
                double i when i < 10 => 5,
                double i when i < 20 => 2,
                _ => 1f,
            };

            scaleFactor *= WidgetDrawingOptions<SpeedPostTrackItem>.ScaleFactor;

            Color drawColor = WidgetDrawingOptions<SpeedPostTrackItem>.Colors[colorVariation];
            OutlineRenderOptions outlineRenderOptions = WidgetDrawingOptions<SpeedPostTrackItem>.OutlineRenderOptions;
            renderer.DrawTexture(BasicTextureType.ArrowedIndicator, renderer.WorldToScreenCoordinates(in Location), angle, renderer.WorldToScreenSize(Size * scaleFactor), drawColor);
            renderer.DrawText(textLocation, drawColor, speed, font, Vector2.One, 0, HorizontalAlignment.Center, VerticalAlignment.Center, outlineRenderOptions);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Speed Post";
            // TODO 20250603 show more of the SpeedPostItem properties (direction, number/dot)
            infoHolder["Speed"] = speed;
        }

        public static void UpdateTrackWidthRatio(bool downscale)
        {
            WidgetDrawingOptions<SpeedPostTrackItem>.ScaleFactor = downscale ? 1 : 2;
        }

    }
    #endregion

    #region MilePostTrackItem
    internal record MilePostTrackItem : TrackItemWidget
    {
        private readonly string distance;
        private readonly float angle;
        private readonly PointD textLocation;

        private static readonly Vector2 fontScale = new Vector2(0.9f, 0.9f);

        public MilePostTrackItem(Models.Track.MilepostTrackItem source, SectionGeometry sectionGeometry) : base(source)
        {
            Size = 1f;
            distance = source.DistanceValue.ToString(CultureInfo.CurrentCulture);
            if (sectionGeometry != null)
            {
                angle = sectionGeometry.DirectionAt(source.Location);

                if (Math.Abs(angle) > MathHelper.PiOver2)
                    angle -= MathHelper.Pi;
            }
            textLocation = Location + (new PointD(-1f * (float)Math.Cos(angle), -1 * (float)Math.Sin(angle)));
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {

            scaleFactor *= WidgetDrawingOptions<MilePostTrackItem>.ScaleFactor;

            Color drawColor = WidgetDrawingOptions<MilePostTrackItem>.Colors[colorVariation];
            OutlineRenderOptions outlineRenderOptions = WidgetDrawingOptions<MilePostTrackItem>.OutlineRenderOptions;

            renderer.DrawLine(4, drawColor, renderer.WorldToScreenCoordinates(Location), renderer.WorldToScreenSize(Size * scaleFactor), angle + MathHelper.PiOver2);
            renderer.DrawLine(4, drawColor, renderer.WorldToScreenCoordinates(Location), renderer.WorldToScreenSize(Size * scaleFactor), angle + MathHelper.PiOver2 + MathHelper.Pi);
            renderer.DrawText(textLocation, drawColor, distance, font, fontScale, angle, HorizontalAlignment.Center, VerticalAlignment.Bottom, outlineRenderOptions);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Mile Post";
            infoHolder["Distance"] = distance;
        }
    }
    #endregion

    #region HazardTrackItem
    internal record HazardTrackItem : TrackItemWidget
    {
        public HazardTrackItem(Models.Track.HazardTrackItem source) : base(source)
        {
            Size = 7f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            renderer.DrawTexture(BasicTextureType.Hazard, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Hazard";
        }
    }
    #endregion

    #region PickupTrackItem
    internal record PickupTrackItem : TrackItemWidget
    {
        public PickupTrackItem(Models.Track.PickupTrackItem source) : base(source)
        {
            Size = 7f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            renderer.DrawTexture(BasicTextureType.Pickup, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Pickup";
        }
    }
    #endregion

    #region LevelCrossingTrackItem
    internal record LevelCrossingTrackItem : TrackItemWidget
    {
        internal readonly bool RoadLevelCrossing;

        public LevelCrossingTrackItem(Models.Track.LevelCrossingTrackItem source) : base(source)
        {
            Size = 5f;
        }

        public LevelCrossingTrackItem(Models.Track.RoadLevelCrossingTrackItem source) : base(source)
        {
            RoadLevelCrossing = true;
            Size = 5f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            renderer.DrawTexture(BasicTextureType.LevelCrossing, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Level Crossing";
        }
    }
    #endregion

    #region SoundRegionTrackItem
    internal record SoundRegionTrackItem : TrackItemWidget
    {
        public SoundRegionTrackItem(Models.Track.SoundRegionTrackItem source) : base(source)
        {
            Size = 5f;
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            renderer.DrawTexture(BasicTextureType.Sound, renderer.WorldToScreenCoordinates(in Location), 0, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Sound Region";
        }
    }
    #endregion

    #region SignalTrackItem
    internal record SignalTrackItem : TrackItemWidget
    {
        private readonly float angle;
        internal readonly bool Normal = true;
        private readonly string signalType;

        public ISignal Signal { get; }

        public SignalTrackItem(Models.Track.SignalTrackItem source, SectionGeometry sectionGeometry, bool normalSignal) : base(source)
        {
            //if (source.SignalObject > -1)
            //    Signal = RuntimeData.Instance.RuntimeReferenceResolver?.SignalById(source.SignalObject);

            signalType = source.SignalType;
            Size = 2f;

            angle = sectionGeometry?.DirectionAt(source.Location) + (source.Direction == TrackDirection.Reverse ? -MathHelper.PiOver2 : MathHelper.PiOver2) ?? 0;

            Normal = normalSignal;
            Vector3 shiftedLocation = source.Location.Location +
                    (0.1f * new Vector3((float)Math.Cos(angle), 0f, -(float)Math.Sin(angle)));
            SetLocation(new WorldLocation(source.Location.TileX, source.Location.TileZ, shiftedLocation));
        }

        public override void Draw(IMapRenderer renderer, ColorVariation colorVariation = ColorVariation.None, double scaleFactor = 1)
        {
            BasicTextureType signalState =
                renderer.Scale switch
                {
                    double scale when scale < 3 => Signal?.State switch
                    {
                        SignalState.Clear => BasicTextureType.SignalDotGreen,
                        SignalState.Approach => BasicTextureType.SignalDotYellow,
                        SignalState.Lock => BasicTextureType.SignalDotRed,
                        _ => BasicTextureType.SignalSmall
                    },
                    double scale when scale < 10 => Signal?.State switch
                    {
                        SignalState.Clear => BasicTextureType.SignalSmallGreen,
                        SignalState.Approach => BasicTextureType.SignalSmallYellow,
                        SignalState.Lock => BasicTextureType.SignalSmallRed,
                        _ => BasicTextureType.SignalSmall
                    },
                    _ => Signal?.State switch
                    {
                        SignalState.Clear => BasicTextureType.SignalGreen,
                        SignalState.Approach => BasicTextureType.SignalYellow,
                        SignalState.Lock => BasicTextureType.SignalRed,
                        _ => BasicTextureType.Signal
                    },
                };

            Size = renderer.Scale switch
            {
                double i when i < 0.5 => 30,
                double i when i < 0.75 => 15,
                double i when i < 1 => 10,
                double i when i < 3 => 7,
                double i when i < 5 => 5,
                double i when i < 8 => 4,
                _ => 3,
            };

            renderer.DrawTexture(signalState, renderer.WorldToScreenCoordinates(in Location), angle, renderer.WorldToScreenSize(Size * scaleFactor), false, false, colorVariation != ColorVariation.None);
        }

        protected override void AddInfoDetails(InformationDictionary infoHolder)
        {
            infoHolder["Item Type"] = "Signal";
            infoHolder["Signal Type"] = Normal ? "Normal" : "Other";
            infoHolder["Signal Name"] = signalType;
        }
    }
    #endregion
}
