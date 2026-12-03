using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace GIS.Framework.Helpers
{
    public static class ApiRunner
    {
        private static readonly HttpClient _httpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            return new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        }

        public static string PostInvoice(string jsonPayload, string authToken, string gstin, string userName, string password, string aspId, string targetUrl)
        {
            LoggerHelper.Log("Entered ApiRunner.PostInvoice");
            LoggerHelper.Log($"Starting API call to CharteredInfo POST endpoint: {targetUrl}...");

            try
            {
                return Task.Run(async () =>
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, targetUrl))
                    {
                        request.Headers.Add("aspid", aspId);
                        request.Headers.Add("password", password);
                        request.Headers.Add("ip-usr", "127.0.0.1");
                        request.Headers.Add("Gstin", gstin);
                        request.Headers.Add("user_name", userName);
                        request.Headers.Add("AuthToken", authToken);
                        request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                        using (var response = await _httpClient.SendAsync(request).ConfigureAwait(false))
                        {
                            string responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            LoggerHelper.Log($"API Response StatusCode: {(int)response.StatusCode}");
                            LoggerHelper.Log($"API Response Body: {responseBody}");
                            return responseBody;
                        }
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Critical Error during API call: {ex.Message}");
                throw;
            }
        }

        public static string GetRequest(string authToken, string gstin, string userName, string password, string aspId, string targetUrl)
        {
            LoggerHelper.Log($"Starting API call to CharteredInfo GET endpoint: {targetUrl}...");

            try
            {
                return Task.Run(async () =>
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                    {
                        request.Headers.Add("aspid", aspId);
                        request.Headers.Add("password", password);
                        request.Headers.Add("ip-usr", "127.0.0.1");
                        request.Headers.Add("Gstin", gstin);
                        request.Headers.Add("user_name", userName);
                        request.Headers.Add("AuthToken", authToken);
                        request.Headers.Add("Accept", "application/json");

                        using (var response = await _httpClient.SendAsync(request).ConfigureAwait(false))
                        {
                            string responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            LoggerHelper.Log($"GET API Response StatusCode: {(int)response.StatusCode}");
                            LoggerHelper.Log($"GET API Response Body: {responseBody}");
                            return responseBody;
                        }
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Critical Error during GET API call: {ex.Message}");
                throw;
            }
        }

        public static string PostCancelInvoice(string jsonPayload, string authToken, string gstin, string userName, string password, string aspId, string targetUrl)
        {
            LoggerHelper.Log("Entered ApiRunner.PostCancelInvoice");
            LoggerHelper.Log($"Starting API call to CharteredInfo Cancel endpoint: {targetUrl}...");

            try
            {
                return Task.Run(async () =>
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, targetUrl))
                    {
                        request.Headers.Add("aspid", aspId);
                        request.Headers.Add("password", password);
                        request.Headers.Add("ip-usr", "127.0.0.1");
                        request.Headers.Add("Gstin", gstin);
                        request.Headers.Add("user_name", userName);
                        request.Headers.Add("AuthToken", authToken);
                        request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                        using (var response = await _httpClient.SendAsync(request).ConfigureAwait(false))
                        {
                            string responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            LoggerHelper.Log($"API Response StatusCode: {(int)response.StatusCode}");
                            LoggerHelper.Log($"API Response Body: {responseBody}");
                            return responseBody;
                        }
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Critical Error during Cancel API call: {ex.Message}");
                throw;
            }
        }
    }
}
