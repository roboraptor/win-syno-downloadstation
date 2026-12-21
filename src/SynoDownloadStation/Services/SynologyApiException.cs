namespace SynoDownloadStation.Services;

public sealed class SynologyApiException : Exception
{
    public int? ErrorCode { get; }
    public string ApiContext { get; }

    public SynologyApiException(string message, int? errorCode = null, string apiContext = "Common", Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        ApiContext = apiContext;
    }
}
