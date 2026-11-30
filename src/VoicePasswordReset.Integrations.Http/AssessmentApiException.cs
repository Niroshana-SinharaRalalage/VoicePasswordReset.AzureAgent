using System.Net;

namespace VoicePasswordReset.Integrations.Http;

public sealed class AssessmentApiException : HttpRequestException
{
    public AssessmentApiException(
        HttpStatusCode statusCode,
        string errorCode,
        TimeSpan? retryAfter)
        : base("The assessment API request failed.", null, statusCode)
    {
        ErrorCode = errorCode;
        RetryAfter = retryAfter;
    }

    public string ErrorCode { get; }
    public TimeSpan? RetryAfter { get; }
}
