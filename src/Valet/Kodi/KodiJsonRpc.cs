using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Valet.App;
using Valet.Logging;

namespace Valet.Kodi;

internal sealed record KodiActivityDetail(string? Title, string? Type);

internal sealed class KodiJsonRpc : IDisposable
{
    private const string Endpoint = "http://localhost:8080/jsonrpc";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;

    public KodiJsonRpc(Config config)
    {
        _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };

        // Kodi v19+ requires Basic auth by default. Defaults are user="kodi", password="" —
        // matches the box defaults exactly so most installs work without further config.
        if (!string.IsNullOrEmpty(config.KodiHttpUsername))
        {
            var creds = $"{config.KodiHttpUsername}:{config.KodiHttpPassword}";
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(creds));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", b64);
        }
    }

    public async Task<(string Activity, KodiActivityDetail? Detail)> ProbeActivityAsync()
    {
        try
        {
            var players = await CallAsync("Player.GetActivePlayers", null).ConfigureAwait(false);
            if (players.ValueKind != JsonValueKind.Array || players.GetArrayLength() == 0)
            {
                return ("idle", null);
            }

            var first = players[0];
            var type = first.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            var playerId = first.TryGetProperty("playerid", out var idEl) ? idEl.GetInt32() : -1;

            if (playerId < 0)
            {
                return ("idle", null);
            }

            var activity = type switch
            {
                "audio" => "playing_audio",
                "video" => "playing_video",
                _ => "idle",
            };

            if (activity == "idle") return ("idle", null);

            var detail = await GetItemDetailAsync(playerId).ConfigureAwait(false);
            return (activity, detail);
        }
        catch (HttpRequestException ex)
        {
            // Connection refused / Kodi off / wrong port — common, not an error.
            Log.Info($"Kodi JSON-RPC unreachable: {ex.Message}");
            return ("unknown", null);
        }
        catch (TaskCanceledException)
        {
            Log.Warn("Kodi JSON-RPC timed out");
            return ("unknown", null);
        }
        catch (Exception ex)
        {
            Log.Error("Kodi JSON-RPC probe", ex);
            return ("unknown", null);
        }
    }

    /// <summary>
    /// Asks Kodi to quit cleanly. Returns true if the request most likely reached Kodi — it may
    /// take several seconds to actually exit, so callers must still poll for process exit.
    /// </summary>
    /// <remarks>
    /// The distinction that matters here is "never delivered" vs "delivered but unconfirmed".
    /// Kodi routinely tears the connection down mid-quit instead of replying, and our 500 ms
    /// client timeout can trip while it shuts down — both look like failures but mean the quit
    /// landed. Reporting those as false made the caller skip its wait and force-kill Kodi while it
    /// was still flushing its library DB, which is the corruption this path exists to avoid.
    /// </remarks>
    public bool TryQuit()
    {
        try
        {
            CallAsync("Application.Quit", null).GetAwaiter().GetResult();
            return true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            // Kodi answered at the HTTP layer and refused — e.g. 401 because remote control is
            // off or credentials are wrong. Definitively not delivered.
            Log.Info($"Kodi JSON-RPC quit rejected ({(int)ex.StatusCode.Value}): {ex.Message}");
            return false;
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException)
        {
            // Never got a connection — RPC disabled, wrong port, Kodi already gone.
            Log.Info($"Kodi JSON-RPC unreachable, quit not delivered: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Info($"Kodi JSON-RPC quit unconfirmed but likely delivered: {ex.Message}");
            return true;
        }
    }

    private async Task<KodiActivityDetail?> GetItemDetailAsync(int playerId)
    {
        var parameters = new
        {
            playerid = playerId,
            properties = new[] { "title", "showtitle" },
        };
        var result = await CallAsync("Player.GetItem", parameters).ConfigureAwait(false);
        if (!result.TryGetProperty("item", out var item)) return null;

        string? title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(title) && item.TryGetProperty("label", out var l))
        {
            title = l.GetString();
        }
        var type = item.TryGetProperty("type", out var ty) ? ty.GetString() : null;
        return new KodiActivityDetail(title, type);
    }

    private async Task<JsonElement> CallAsync(string method, object? parameters)
    {
        var req = new
        {
            jsonrpc = "2.0",
            method,
            @params = parameters,
            id = 1,
        };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(Endpoint, content).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("result", out var result))
        {
            throw new InvalidOperationException("JSON-RPC response missing 'result'");
        }
        return result.Clone(); // detach from the disposing JsonDocument
    }

    public void Dispose() => _http.Dispose();
}
