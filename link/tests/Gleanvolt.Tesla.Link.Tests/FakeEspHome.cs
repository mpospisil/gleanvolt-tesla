using System.Net;
using System.Text;

namespace Gleanvolt.Tesla.Link.Tests;

/// <summary>
/// Stands in for an ESP32 running ESPHome's <c>web_server</c> with yoziru/esphome-tesla-ble. The JSON shapes follow
/// ESPHome 2026.12.0's web_server.cpp (entities addressed by name; sensor <c>value</c> a float or null, number
/// <c>value</c> a string, binary sensor and switch <c>value</c> a boolean), not captures from a real device.
/// </summary>
internal sealed class FakeEspHome : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _answers = [];
    private readonly HashSet<string> _actions = [];

    /// <summary>When set, a request without this Basic user and password is answered 401.</summary>
    public (string User, string Password)? Auth { get; set; }

    /// <summary>When set, every request throws this instead of answering.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Every request seen, in order, with its path unescaped (<c>GET /number/Charging Amps</c>).</summary>
    public List<string> Requests { get; } = [];

    /// <summary>
    /// Answers GET <c>/&lt;domain&gt;/&lt;name&gt;</c> with these bodies in turn; the last repeats.
    /// </summary>
    public FakeEspHome Get(string domain, string name, params string[] bodies)
    {
        _answers[$"/{domain}/{name}"] = new Queue<(HttpStatusCode, string)>(bodies.Select(b => (HttpStatusCode.OK, b)));
        return this;
    }

    /// <summary>Answers GET <c>/&lt;domain&gt;/&lt;name&gt;</c> with this status and body.</summary>
    public FakeEspHome GetStatus(string domain, string name, HttpStatusCode status, string body)
    {
        _answers[$"/{domain}/{name}"] = new Queue<(HttpStatusCode, string)>([(status, body)]);
        return this;
    }

    /// <summary>Accepts POST <c>/&lt;domain&gt;/&lt;name&gt;/&lt;action&gt;</c> with 200 and no body.</summary>
    public FakeEspHome Post(string domain, string name, string action)
    {
        _actions.Add($"/{domain}/{name}/{action}");
        return this;
    }

    public HttpClient Client() => new(this);

    /// <summary>The requests seen for one path, e.g. <c>GET /number/Charging Amps</c>.</summary>
    public int Count(string request) => Requests.Count(r => r == request || r.StartsWith(request + "?", StringComparison.Ordinal));

    public static string Sensor(string name, double? value) =>
        $$"""{"id":"sensor/{{name}}","value":{{(value is { } v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")}},"state":"{{(value is null ? "NA" : "x")}}"}""";

    public static string Binary(string domain, string name, bool on) =>
        $$"""{"id":"{{domain}}/{{name}}","value":{{(on ? "true" : "false")}},"state":"{{(on ? "ON" : "OFF")}}"}""";

    public static string Number(string name, double? value) =>
        $$"""{"id":"number/{{name}}","value":"{{(value is { } v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NaN")}}","state":"x"}""";

    public static string Text(string name, string value) =>
        $$"""{"id":"text_sensor/{{name}}","value":"{{value}}","state":"{{value}}"}""";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        Requests.Add($"{request.Method} {path}{request.RequestUri.Query}");
        if (Throws is not null)
        {
            throw Throws;
        }

        if (Auth is { } auth)
        {
            var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.User}:{auth.Password}"));
            if (request.Headers.Authorization is not { Scheme: "Basic" } header || header.Parameter != expected)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
        }

        if (request.Method == HttpMethod.Post)
        {
            return Task.FromResult(new HttpResponseMessage(_actions.Contains(path) ? HttpStatusCode.OK : HttpStatusCode.NotFound));
        }

        if (request.Method == HttpMethod.Get && _answers.TryGetValue(path, out var queue))
        {
            var (status, body) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
