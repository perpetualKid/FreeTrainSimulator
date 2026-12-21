using System.Text.Json.Serialization;

namespace FreeTrainSimulator.SimulatorVerifier
{
    [JsonConverter(typeof(JsonStringEnumConverter<VerificationOutcome>))]
    internal enum VerificationOutcome
    {
        [JsonStringEnumMemberName("passed")]
        Passed = 0,
        [JsonStringEnumMemberName("mismatch")]
        Mismatch = 1,
        [JsonStringEnumMemberName("invalid-arguments")]
        InvalidArguments = 2,
        [JsonStringEnumMemberName("error")]
        Error = 3,
        [JsonStringEnumMemberName("inspected")]
        Inspected = 4,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<VerificationCommand>))]
    internal enum VerificationCommand
    {
        [JsonStringEnumMemberName("command-line")]
        CommandLine,
        [JsonStringEnumMemberName("compare-save")]
        CompareSave,
        [JsonStringEnumMemberName("verify-journal")]
        VerifyJournal,
        [JsonStringEnumMemberName("inspect-journal")]
        InspectJournal,
        [JsonStringEnumMemberName("inspect-marker")]
        InspectMarker,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<JournalMismatchField>))]
    internal enum JournalMismatchField
    {
        [JsonStringEnumMemberName("cutoffClock")]
        CutoffClock,
        [JsonStringEnumMemberName("brake")]
        Brake,
        [JsonStringEnumMemberName("tornTail")]
        TornTail,
        [JsonStringEnumMemberName("weatherFidelity")]
        WeatherFidelity,
        [JsonStringEnumMemberName("adhesionFidelity")]
        AdhesionFidelity,
        [JsonStringEnumMemberName("slipperyTrackFidelity")]
        SlipperyTrackFidelity,
        [JsonStringEnumMemberName("commandFidelity")]
        CommandFidelity,
    }
}
