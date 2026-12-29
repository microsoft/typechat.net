// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;
using System.Net.Http;

/// <summary>
/// Extension methods for working with Http 
/// </summary>
internal static class HttpEx
{
    /// <summary>
    /// Send a REST request and retain the raw reply for <see cref="CompletionInfo.Raw"/>.
    /// </summary>
    internal static async Task<(TResponse Response, string Raw)> GetJsonResponseWithRawAsync<TRequest, TResponse>(this HttpClient client, string endpoint, TRequest request, int maxRetries, int retryPauseMs, IApiTokenProvider? tokenProvider, CancellationToken cancelToken)
    {
        for (int retryCount = 0; ; retryCount++)
        {
            cancelToken.ThrowIfCancellationRequested();
            long delayMs;
            using (var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = Json.ToJsonMessage(request) })
            {
                if (tokenProvider is not null)
                {
                    string apiToken = await tokenProvider.GetAccessTokenAsync(cancelToken).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(apiToken) || apiToken.Any(c => c < '!' || c > '~'))
                    {
                        throw new InvalidOperationException("The token provider must return a nonempty, header-safe bearer token.");
                    }
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
                }
                using HttpResponseMessage response = await client.SendAsync(httpRequest, cancelToken).ConfigureAwait(false);
                if (!response.StatusCode.IsTransientError() || retryCount >= maxRetries)
                {
                    response.EnsureSuccessStatusCode();
                    string raw = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return (Json.Parse<TResponse>(raw), raw);
                }
                delayMs = RetryAfter.GetDelayMs(response.Headers, retryPauseMs, maxRetries, DateTimeOffset.UtcNow);
            }
            // Task.Delay(int) cannot represent every valid capped delay in one timer.
            while (delayMs > 0)
            {
                int interval = (int)Math.Min(delayMs, int.MaxValue);
                await Task.Delay(interval, cancelToken).ConfigureAwait(false);
                delayMs -= interval;
            }
        }
    }

    internal static bool IsTransientError(this HttpStatusCode status)
    {
        switch (status)
        {
            default:
                return false;

            case (HttpStatusCode)429: // Too many requests
            case HttpStatusCode.InternalServerError:
            case HttpStatusCode.BadGateway:
            case HttpStatusCode.ServiceUnavailable:
            case HttpStatusCode.GatewayTimeout:
                break;
        }

        return true;
    }
}
