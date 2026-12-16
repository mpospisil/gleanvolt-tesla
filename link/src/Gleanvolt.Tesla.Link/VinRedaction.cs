using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Gleanvolt.Tesla.Link;

/// <summary>
/// Keeps the car's VIN out of whatever runs between <see cref="Hide"/> and <see cref="Restore"/> (the recording a tester
/// attaches to a public issue). <see cref="Hide"/> rewrites <c>/api/1/vehicles/&lt;VIN&gt;/</c> to
/// <c>/api/1/vehicles/VIN/</c>; <see cref="Restore"/> puts the real VIN back before the request leaves and replaces it
/// with <c>VIN</c> in the answer's body on the way back. The link never reads the VIN from an answer.
/// </summary>
internal static partial class VinRedaction
{
    /// <summary>What the VIN reads as in between.</summary>
    public const string Placeholder = "VIN";

    private static readonly HttpRequestOptionsKey<Uri> RealUri = new("Gleanvolt.Tesla.Link.RealUri");

    [GeneratedRegex("^(?<before>.*?/api/1/vehicles/)(?<vin>[^/]+)(?<after>/.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VehiclePath();

    /// <summary>The outer handler: the request's VIN becomes <see cref="Placeholder"/>.</summary>
    public sealed class Hide : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri
                && VehiclePath().Match(uri.AbsolutePath) is { Success: true } match
                && match.Groups["vin"].Value != Placeholder)
            {
                request.Options.Set(RealUri, uri);
                var path = match.Groups["before"].Value + Placeholder + match.Groups["after"].Value;
                request.RequestUri = new UriBuilder(uri) { Path = path }.Uri;
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The inner handler: the real VIN goes out, and comes back as <see cref="Placeholder"/>.</summary>
    public sealed class Restore : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.Options.TryGetValue(RealUri, out var real))
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }

            var vin = Uri.UnescapeDataString(VehiclePath().Match(real.AbsolutePath).Groups["vin"].Value);
            request.RequestUri = real;
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.Content is { } content && vin.Length > 0)
            {
                var text = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (text.Contains(vin, StringComparison.OrdinalIgnoreCase))
                {
                    var headers = content.Headers.ToList();
                    response.Content = new StringContent(text.Replace(vin, Placeholder, StringComparison.OrdinalIgnoreCase));
                    response.Content.Headers.Clear();
                    foreach (var (name, values) in headers)
                    {
                        if (!string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            response.Content.Headers.TryAddWithoutValidation(name, values);
                        }
                    }

                    content.Dispose();
                }
            }

            return response;
        }
    }
}
