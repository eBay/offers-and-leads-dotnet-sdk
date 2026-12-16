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

using System.IO;
using System.Net;
using System.Net.Http;
using EBay.OffersAndLeads.Configuration;
using EBay.OffersAndLeads.Exceptions;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Extensions;
using Microsoft.Kiota.Abstractions.Serialization;

#nullable enable

namespace EBay.OffersAndLeads.Clients.Rest;

internal static class RestInvocation
{
    internal static async Task<T> CallAsync<T>(
        ITokenContext tokenContext,
        string? accessToken,
        Func<Task<T>> op)
    {
        try
        {
            return await tokenContext.RunAsync(accessToken, op).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.ResponseStatusCode == (int)HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedException(ex);
        }
    }

    internal static async Task CallAsync(
        ITokenContext tokenContext,
        string? accessToken,
        Func<Task> op)
    {
        try
        {
            await tokenContext.RunAsync(accessToken, op).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.ResponseStatusCode == (int)HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedException(ex);
        }
    }

    internal static void ApplyHeaders(
        RequestHeaders headers,
        OffersAndLeadsConfiguration config,
        RequestOptions? callOptions)
    {
        foreach (var header in config.DefaultRequestOptions.Headers)
        {
            headers.TryAdd(header.Key, header.Value);
        }
        if (callOptions is null)
        {
            return;
        }
        foreach (var header in callOptions.Headers)
        {
            headers[header.Key] = new[] { header.Value };
        }
    }

    internal static MultipartBody CreateMultipartPlaceholder()
    {
        // Kiota serializes this argument while building the request and requires a part.
        // AttachMultipartFileAsync replaces the serialized content with the caller's file.
        var body = new MultipartBody();
        body.AddOrReplacePart("file", "text/plain", string.Empty);
        return body;
    }

    internal static async Task<T?> SendMultipartFileAsync<T>(
        IRequestAdapter adapter,
        RequestInformation requestInfo,
        string partName,
        Stream fileContent,
        string fileName,
        ParsableFactory<T> responseFactory,
        CancellationToken ct) where T : IParsable
    {
        await AttachMultipartFileAsync(requestInfo, partName, fileContent, fileName, ct).ConfigureAwait(false);
        return await adapter.SendAsync(requestInfo, responseFactory, default, ct).ConfigureAwait(false);
    }

    internal static async Task SendMultipartFileAsync(
        IRequestAdapter adapter,
        RequestInformation requestInfo,
        string partName,
        Stream fileContent,
        string fileName,
        CancellationToken ct)
    {
        await AttachMultipartFileAsync(requestInfo, partName, fileContent, fileName, ct).ConfigureAwait(false);
        await adapter.SendNoContentAsync(requestInfo, default, ct).ConfigureAwait(false);
    }

    private static async Task AttachMultipartFileAsync(
        RequestInformation requestInfo,
        string partName,
        Stream fileContent,
        string fileName,
        CancellationToken ct)
    {
        // Not disposed: disposing the multipart content would dispose its StreamContent and close
        // fileContent, which belongs to the caller. It holds nothing else that needs disposing.
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StreamContent(fileContent), partName, fileName);
        var memStream = new MemoryStream();
#if NETFRAMEWORK
        ct.ThrowIfCancellationRequested();
        await multipart.CopyToAsync(memStream).ConfigureAwait(false);
#else
        await multipart.CopyToAsync(memStream, ct).ConfigureAwait(false);
#endif
        memStream.Position = 0;
        requestInfo.Content?.Dispose();
        requestInfo.Headers.Remove("Content-Type");
        requestInfo.SetStreamContent(memStream, multipart.Headers.ContentType!.ToString());
    }
}
