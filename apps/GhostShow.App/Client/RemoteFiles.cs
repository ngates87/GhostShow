using System.Text.Json;
using System.Text.Json.Nodes;

namespace GhostShow.App.Client;

/// <summary>
/// Files to and from the show computer, as a paired device over HTTP (libs/GhostShow.Web/RemoteServer.Files.cs): a sound
/// or a VenueMagic project sent, a show's zip fetched. The show computer's own window has its folders instead, and no
/// address to send to (<see cref="IsAvailable"/>).
/// </summary>
sealed class RemoteFiles(RemoteEndpoint endpoint)
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };   // a big sound on a slow network takes a while

    /// <summary>Over the network, as a device: the window's in-memory connection has no address.</summary>
    public bool IsAvailable => endpoint.Connect is null;

    string Token => Uri.EscapeDataString(endpoint.Token() ?? "");

    /// <summary>
    /// Sends a file (<paramref name="kind"/>: sound, venueMagic): the show computer's answer (a sound's <c>path</c>
    /// there, an import's <c>summary</c>), or why not.
    /// </summary>
    /// <param name="query">More of the address, e.g. <c>&amp;discardUnsaved=true</c>.</param>
    public async Task<(string? Error, JsonObject? Answer)> SendAsync(string kind, string fileName, Stream content, string query = "")
    {
        try
        {
            using var response = await Http.PostAsync($"{endpoint.Origin}/api/upload?token={Token}&kind={kind}&name={Uri.EscapeDataString(fileName)}{query}",
                                                      new StreamContent(content));
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject;
            if (answer?["error"]?.GetValue<string>() is { } error) return (error, null);
            return response.IsSuccessStatusCode && answer is not null ? (null, answer) : ($"The show computer couldn't take {fileName} ({(int)response.StatusCode}).", null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException)
        {
            return ($"Couldn't send {fileName} to the show computer: {e.Message}", null);
        }
    }

    /// <summary>Where a show's zip comes from: the open show (null), or one in the library by name.</summary>
    public Uri ZipAddress(string? name) =>
        new($"{endpoint.Origin}/api/show.zip?token={Token}" + (name is null ? "" : $"&name={Uri.EscapeDataString(name)}"));
}
