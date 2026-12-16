// Copyright 2026 eBay Inc.
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Http.HttpClientLibrary.Extensions;

namespace EBay.OffersAndLeads.Configuration;

/// <summary>
/// Content headers, such as <c>Content-Language</c>, requested for one call. .NET keeps these on
/// <see cref="HttpContent"/>, so Kiota drops them from a request without a body; this option carries
/// them to <see cref="ContentHeadersHandler"/> instead. Content-Type and Content-Length stay with
/// Kiota, which sets them from the body it serializes.
/// </summary>
internal sealed class ContentHeadersOption : IRequestOption
{
    private static readonly HashSet<string> CarriedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow",
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Content-Location",
        "Content-MD5",
        "Content-Range",
        "Expires",
        "Last-Modified"
    };

    public IDictionary<string, string> Headers { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static bool Carries(string headerName) => CarriedNames.Contains(headerName);
}

/// <summary>
/// Sends the <see cref="ContentHeadersOption"/> headers on the request content, giving a request without
/// a body an empty one, so a GET carries <c>Content-Language</c> like it does in the other SDK languages.
/// </summary>
internal sealed class ContentHeadersHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var option = request.GetRequestOption<ContentHeadersOption>();
        if (option is not null && option.Headers.Count > 0)
        {
            request.Content ??= new ByteArrayContent(Array.Empty<byte>());
            foreach (var header in option.Headers)
            {
                request.Content.Headers.Remove(header.Key);
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        return base.SendAsync(request, ct);
    }
}
