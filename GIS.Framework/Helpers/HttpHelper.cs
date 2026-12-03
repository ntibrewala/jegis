using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace GIS.Framework.Helpers
{
    internal static class HttpHelper
    {
        private static readonly HttpClient _httpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            return new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        }

        public static async Task<T> GetAsync<T>(string url, Dictionary<string, string> headers)
        {
            LoggerHelper.Log($"Preparing generic GET request to {url}");

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        request.Headers.Add(header.Key, header.Value);
                    }
                }

                request.Headers.Add("Accept", "application/json");

                try
                {
                    LoggerHelper.Log("Sending request...");
                    using (var response = await _httpClient.SendAsync(request).ConfigureAwait(false))
                    {
                        LoggerHelper.Log($"Received response with StatusCode: {(int)response.StatusCode}");
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        LoggerHelper.Log($"Response body: {json}");

                        if (!response.IsSuccessStatusCode)
                        {
                            LoggerHelper.Log($"Warning: API returned non-success status code {(int)response.StatusCode}. Attempting to parse error JSON...");
                        }

                        return JsonConvert.DeserializeObject<T>(json);
                    }
                }
                catch (Exception ex)
                {
                    LoggerHelper.LogError($"HttpHelper.GetAsync to {url}", ex);
                    throw;
                }
            }
        }
    }
}
