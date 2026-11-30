using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace LumivaraMultiClient.Services
{
    public static class HttpHelper
    {
        private static readonly HttpClient _client;

        static HttpHelper()
        {
            _client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _client.DefaultRequestHeaders.Clear();
            _client.DefaultRequestHeaders.Add("User-Agent", "LumivaraMultiClient/1.0");
        }

        public static async Task<string> GetStringAsync(string url, int retryCount = 1)
        {
            Exception lastEx = null;
            for (int attempt = 0; attempt <= retryCount; attempt++)
            {
                try { return await _client.GetStringAsync(url); }
                catch (Exception ex)
                {
                    lastEx = ex;
                    if (attempt < retryCount) await Task.Delay(1000);
                }
            }
            throw lastEx ?? new Exception("HTTP request failed");
        }

        public static async Task<string> GetStringWithCacheBustAsync(string url, int retryCount = 1)
        {
            string cacheBustUrl = url + (url.Contains("?") ? "&" : "?") + "t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return await GetStringAsync(cacheBustUrl, retryCount);
        }

        public static async Task<byte[]> GetBytesAsync(string url)
        {
            return await _client.GetByteArrayAsync(url);
        }
    }
}