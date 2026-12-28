using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.Track;

using Microsoft.Extensions.Logging;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal partial class TrackSectionModelImportHandler : ContentHandlerBase<TrackSectionModel>
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Added track sections from {FilePath} with length and angle both zero [{SectionIds}]")]
        private static partial void LogZeroLengthAndAngleSections(ILogger logger, string filePath, string sectionIds);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Added track paths from {FilePath} with no elements [{PathIds}]")]
        private static partial void LogEmptyTrackPaths(ILogger logger, string filePath, string pathIds);

        public static Task<TrackSectionModel> ExpandTrackSectionModel(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            Task<TrackSectionModel> modelTask = Convert(routeModel, cancellationToken);
            modelTaskCache[routeModel.Hierarchy(routeModel.Id)] = modelTask;
            return modelTask;
        }

        private static async Task<TrackSectionModel> Convert(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            string trackSectionsFilePath = routeModel.MstsRouteFolder().TrackSectionFile;
            TrackSectionsFile trackSectionsFile = new TrackSectionsFile(trackSectionsFilePath);
            trackSectionsFile.AddRouteTSectionDatFile(routeModel.MstsRouteFolder().RouteTrackSectionFile);

            TrackSectionModel trackSectionModel = new TrackSectionModel()
            {
                Id = routeModel.Id,
                TrackSections = trackSectionsFile.TrackSections?.Select(trackSection => new TrackSection()
                {
                    SectionIndex = trackSection.Key,
                    Angle = trackSection.Value.Angle,
                    Radius = trackSection.Value.Radius,
                    Curved = trackSection.Value.Curved,
                    Length = trackSection.Value.Length,
                    Gauge = trackSection.Value.Width,
                }).ToImmutableDictionary((trackSection) => trackSection.SectionIndex),
                TrackShapes = trackSectionsFile.TrackShapes?.Where(t => !string.IsNullOrEmpty(t.Value.FileName)).Select(trackShape => new TrackShape()
                {
                    ShapeIndex = trackShape.Key,
                    FileName = trackShape.Value.FileName,
                    ClearanceDistance = (float)trackShape.Value.ClearanceDistance,
                    MainRoute = trackShape.Value.MainRoute,
                    ShapeType = trackShape.Value.TunnelShape ? ShapeType.Tunnel : trackShape.Value.RoadShape ? ShapeType.Road : ShapeType.None,
                }).ToImmutableDictionary((trackShape) => trackShape.ShapeIndex),
                TrackShapePaths = trackSectionsFile.TrackShapes?.Where(t => !string.IsNullOrEmpty(t.Value.FileName)).
                        ToDictionary(trackShape => trackShape.Key, trackShape => trackShape.Value.SectionIndices.Select(sectionIndex => new TrackShapePath()
                        {
                            TrackSections = sectionIndex.TrackSections.ToImmutableArray(),
                            ShapeOffset = new TrackShapeOffset(sectionIndex.Offset, sectionIndex.AngularOffset)
                        }).ToImmutableArray()).
                Concat(
                    trackSectionsFile.TrackSectionIndex?.ToDictionary(dynamicTrackSection => dynamicTrackSection.Key, dynamicTrackSection => ImmutableArray.Create(new TrackShapePath()
                    {
                        TrackSections = dynamicTrackSection.Value.TrackSections.ToImmutableArray(),
                    })) ??
                        ImmutableDictionary<int, ImmutableArray<TrackShapePath>>.Empty.ToDictionary()
                        ).ToImmutableDictionary(),
            };

            ILogger logger = ApplicationSession.GetLogger(typeof(TrackSectionModelImportHandler));
            if (logger.IsEnabled(LogLevel.Warning))
            {
                IEnumerable<int> items = trackSectionsFile.TrackSections?.Values.Where(t => t.Length == 0 && t.Angle == 0).Select(t => t.SectionIndex);
                if (items?.Any() ?? false)
                    LogZeroLengthAndAngleSections(logger, trackSectionsFilePath, string.Join(", ", items));
                items = trackSectionsFile.TrackSectionIndex?.Where(t => t.Value.TrackSections?.Length == 0).Select(t => t.Key);
                if (items?.Any() ?? false)
                    LogEmptyTrackPaths(logger, trackSectionsFilePath, string.Join(", ", items));
            }

            await routeModel.SaveImportedAsync(trackSectionModel, cancellationToken).ConfigureAwait(false);

            return trackSectionModel;
        }
    }
}
