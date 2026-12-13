namespace StockAnalyzer.Core.ReadOnly.SharedData;

public static class SharedDataErrorCodes
{
    public const string SharedDataRootUnset = "SHARED_DATA_ROOT_UNSET";
    public const string SharedDataFileNotFound = "SHARED_DATA_FILE_NOT_FOUND";
    public const string InvalidPathOutOfRoot = "INVALID_PATH_OUT_OF_ROOT";
    public const string ArtifactNotReady = "ARTIFACT_NOT_READY";
    public const string WeightDataUnavailable = "WEIGHT_DATA_UNAVAILABLE";
    public const string InvalidArgument = "INVALID_ARGUMENT";
}
