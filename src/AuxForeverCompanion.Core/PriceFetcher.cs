using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AuxForeverCompanion.Core
{
    public sealed class HttpFetchReceipt
    {
        public string Url { get; set; }
        public string RawRequestText { get; set; }
        public int BytesSent { get; set; }
        public int BytesReceived { get; set; }
        public int StatusCode { get; set; }
        public bool NotModified { get; set; }
        public string ETag { get; set; }
        public string Body { get; set; }
    }

    /// <summary>
    /// Download-only HTTPS GET client locked strictly to the public auxForever price data prefix.
    /// Disables cookies, disables redirects, rejects any non-allowlisted URL, caps response size,
    /// and captures the exact outbound HTTP/1.1 request text for inspection.
    /// </summary>
    public sealed class PriceFetcher : IDisposable
    {
        public const string AllowedPrefix = "https://raw.githubusercontent.com/TylerHampton/aux-forever-companion/data/";
        public const string UserAgent = "auxForeverCompanion/1.0";
        public const int MaxResponseBytes = 16 * 1024 * 1024; // 16 MB hard cap

        private readonly HttpClient _client;
        private readonly bool _ownsClient;

        public PriceFetcher(HttpMessageHandler customHandler = null)
        {
            if (customHandler != null)
            {
                _client = new HttpClient(customHandler, disposeHandler: false);
                _ownsClient = true;
            }
            else
            {
                var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
                };
                _client = new HttpClient(handler, disposeHandler: true);
                _ownsClient = true;
            }
            _client.Timeout = TimeSpan.FromSeconds(30);
        }

        public static string BuildManifestUrl()
        {
            return AllowedPrefix + "index.json";
        }

        public static string BuildMarketUrl(string region, string marketSlug)
        {
            if (!StrictJson.IsSafeRegion(region))
                throw new ArgumentException("Invalid region: " + region, "region");
            if (!StrictJson.IsSafeSlug(marketSlug))
                throw new ArgumentException("Invalid market slug: " + marketSlug, "marketSlug");
            return AllowedPrefix + region + "/" + marketSlug + ".json";
        }

        public static void ValidateUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                throw new InvalidOperationException("URL cannot be empty.");
            if (!url.StartsWith(AllowedPrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Blocked URL outside allowlist: " + url);
            if (url.IndexOf("..", StringComparison.Ordinal) >= 0 || url.IndexOf('?') >= 0 || url.IndexOf('#') >= 0)
                throw new InvalidOperationException("Blocked URL with disallowed path or query characters: " + url);

            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
                throw new InvalidOperationException("Invalid URL: " + url);
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only HTTPS is allowed.");
            if (!string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Host outside allowlist: " + uri.Host);
        }

        public static string FormatOutboundRequest(Uri uri, string ifNoneMatch)
        {
            var sb = new StringBuilder();
            sb.Append("GET ").Append(uri.AbsolutePath).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(uri.Host).Append("\r\n");
            sb.Append("Accept-Encoding: gzip, deflate\r\n");
            if (!string.IsNullOrEmpty(ifNoneMatch))
                sb.Append("If-None-Match: ").Append(ifNoneMatch).Append("\r\n");
            sb.Append("User-Agent: ").Append(UserAgent).Append("\r\n");
            sb.Append("\r\n");
            return sb.ToString();
        }

        public async Task<HttpFetchReceipt> GetAsync(string url, string ifNoneMatch = null, CancellationToken ct = default(CancellationToken))
        {
            ValidateUrl(url);
            var uri = new Uri(url, UriKind.Absolute);

            string rawRequest = FormatOutboundRequest(uri, ifNoneMatch);
            int bytesSent = Encoding.ASCII.GetByteCount(rawRequest);

            using (var req = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                if (!string.IsNullOrEmpty(ifNoneMatch))
                    req.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);

                using (var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    int status = (int)resp.StatusCode;

                    // Explicitly refuse redirects so traffic can never leave the allowlisted host.
                    if (status >= 300 && status <= 399 && status != 304)
                        throw new InvalidOperationException("Blocked unexpected HTTP redirect (" + status + ").");

                    string etag = resp.Headers.ETag != null ? resp.Headers.ETag.Tag : null;

                    if (status == 304)
                    {
                        return new HttpFetchReceipt
                        {
                            Url = url,
                            RawRequestText = rawRequest,
                            BytesSent = bytesSent,
                            BytesReceived = 0,
                            StatusCode = 304,
                            NotModified = true,
                            ETag = etag ?? ifNoneMatch,
                            Body = null
                        };
                    }

                    if (!resp.IsSuccessStatusCode)
                        throw new HttpRequestException("HTTP " + status + " fetching " + url);

                    if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > MaxResponseBytes)
                        throw new InvalidDataException("Response exceeds maximum allowed size.");

                    byte[] rawBytes;
                    using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        int read;
                        long total = 0;
                        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            total += read;
                            if (total > MaxResponseBytes)
                                throw new InvalidDataException("Response exceeded maximum allowed size while downloading.");
                            ms.Write(buffer, 0, read);
                        }
                        rawBytes = ms.ToArray();
                    }

                    return new HttpFetchReceipt
                    {
                        Url = url,
                        RawRequestText = rawRequest,
                        BytesSent = bytesSent,
                        BytesReceived = rawBytes.Length,
                        StatusCode = status,
                        NotModified = false,
                        ETag = etag,
                        Body = Encoding.UTF8.GetString(rawBytes)
                    };
                }
            }
        }

        public void Dispose()
        {
            if (_ownsClient)
                _client.Dispose();
        }
    }
}
