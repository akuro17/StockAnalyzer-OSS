namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// A stored data file exists but could not be read (for example while another process is rewriting it).
/// Not retried automatically; the caller reports it as transient.
/// </summary>
public sealed class DataUnavailableException : Exception
{
    public DataUnavailableException(
        string message,
        Exception? innerException = null,
        bool isBusy = false,
        bool isSchemaUnsupported = false) : base(message, innerException)
    {
        IsBusy = isBusy;
        IsSchemaUnsupported = isSchemaUnsupported;
    }

    public bool IsBusy { get; }

    public bool IsSchemaUnsupported { get; }
}
