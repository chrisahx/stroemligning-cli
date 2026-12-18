using System.Net;

namespace Stroem.Core;

/// <summary>API request or response failure.</summary>
public class ApiException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    /// <summary>HTTP status when available.</summary>
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
/// <summary>Endpoint is not available anonymously.</summary>
public sealed class UnsupportedFeatureException() : ApiException("This feature is not available anonymously.", HttpStatusCode.Unauthorized);
/// <summary>Server quota exhausted.</summary>
/// <param name="retryAt">Earliest retry instant.</param>
public sealed class RateLimitException(DateTimeOffset retryAt) : ApiException("Rate limit reached.", HttpStatusCode.TooManyRequests)
{
    /// <summary>Earliest retry instant.</summary>
    public DateTimeOffset RetryAt { get; } = retryAt;
}
