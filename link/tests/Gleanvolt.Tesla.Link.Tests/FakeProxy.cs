using System.Net;
using System.Text;

namespace Gleanvolt.Tesla.Link.Tests;

/// <summary>
/// Stands in for TeslaBleHttpProxy 2.5.0. The JSON it answers with is SYNTHETIC: written from the proxy's README (Fleet-API
/// shaped, wrapped as <c>response.response.&lt;endpoint&gt;</c>; commands carry <c>result</c> and <c>reason</c>, failures are
/// HTTP 503), not captured from a real proxy.
/// </summary>
internal sealed class FakeProxy : HttpMessageHandler
{
    private readonly List<(string PathContains, HttpStatusCode Status, string Json)> _routes = [];

    /// <summary>When set, every request throws this instead of answering.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Every request seen, in order.</summary>
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Answers requests whose path and query contain <paramref name="pathContains"/>. The first match wins.</summary>
    public FakeProxy On(string pathContains, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes.Add((pathContains, status, json));
        return this;
    }

    public HttpClient Client() => new(this) { BaseAddress = new Uri("http://proxy.test:8080") };

    /// <summary>The body_controller_state of a sleeping or waking car.</summary>
    public static string BodyController(bool asleep) =>
        $$$"""{"response":{"response":{"vehicleSleepStatus":"{{{(asleep ? "VEHICLE_SLEEP_STATUS_ASLEEP" : "VEHICLE_SLEEP_STATUS_AWAKE")}}}" } } }""";

    /// <summary>The vehicle_data of an awake car.</summary>
    public static string ChargeState(int level, int limit, string state, int amps, double rangeMiles) =>
        $$$"""{"response":{"response":{"charge_state":{"battery_level":{{{level}}},"charge_limit_soc":{{{limit}}},"charging_state":"{{{state}}}","charge_amps":{{{amps}}},"battery_range":{{{rangeMiles.ToString(System.Globalization.CultureInfo.InvariantCulture)}}} } } } }""";

    /// <summary>A command's answer.</summary>
    public static string Command(bool result, string reason) =>
        $$$"""{"response":{"result":{{{(result ? "true" : "false")}}},"reason":"{{{reason}}}" } }""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, body));
        if (Throws is not null)
        {
            throw Throws;
        }

        var target = request.RequestUri!.PathAndQuery;
        foreach (var (contains, status, json) in _routes)
        {
            if (target.Contains(contains, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

/// <summary>A request the fake proxy saw.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Url, string? Body);
