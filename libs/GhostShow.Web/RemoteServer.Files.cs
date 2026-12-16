using System.Text.Json.Nodes;
using GhostShow.Core.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace GhostShow.Web;

// Files from and to a device's browser (docs/plan-remote.md, step 8 part 3). A browser page can't hand the show computer
// a path, so what it picks comes as an upload (POST /api/upload), and a show goes out as a zip (GET /api/show.zip). The
// show computer decides where a file goes. Both are an editor's, like the File menu, with the device's token.
public sealed partial class RemoteServer
{
    /// <summary>A sound file can be big; a WAV of a whole show's soundtrack, more so.</summary>
    const long MaxUpload = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// <c>POST /api/upload?token=…&amp;kind=sound|venueMagic&amp;name=…</c>, the file as the body. A sound is kept where the show
    /// keeps its sounds, and what a clip stores to play it comes back (<c>{"file"}</c>: "audio/scream.wav"). A
    /// VenueMagic project (.vmp, or a .zip of its folder) becomes the open show (<c>{"summary"}</c>), with
    /// <c>discardUnsaved=true</c> once the person agreed to lose a show never saved. <c>{"error"}</c> says why not.
    /// </summary>
    async Task UploadAsync(HttpContext context)
    {
        if (await EditorAsync(context) is not { } device) return;
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxUpload;
        string name = context.Request.Query["name"].ToString();
        JsonObject answer;
        switch (context.Request.Query["kind"].ToString())
        {
            case "sound":
                var (error, file) = await await _host.InvokeAsync(() => _host.Control.ReceiveSoundAsync(context.Request.Body, name));
                answer = error is null ? new JsonObject { ["file"] = file } : new JsonObject { ["error"] = error };
                break;
            case "venueMagic":
                bool discard = context.Request.Query["discardUnsaved"] == "true";
                var import = await await _host.InvokeAsync(() => _host.Control.ImportVenueMagicAsync(context.Request.Body, name, discard));
                answer = import.Error is { } refused ? new JsonObject { ["error"] = refused } : new JsonObject { ["summary"] = import.Summary };
                break;
            default:
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                answer = new JsonObject { ["error"] = "The show computer didn't understand that." };
                break;
        }
        if (answer["error"] is null) _logger.LogInformation("{Device}: sent {File}.", device.Name, name);
        await context.Response.WriteAsJsonAsync(answer, context.RequestAborted);
    }

    /// <summary>
    /// <c>GET /api/show.zip?token=…[&amp;name=…]</c>: a show as a zip, its folder inside: the open one (saved first), or one in
    /// the library by name. A show never saved can't be: the answer says so, as text.
    /// </summary>
    async Task DownloadShowAsync(HttpContext context)
    {
        if (await EditorAsync(context) is null) return;
        string? name = context.Request.Query["name"].ToString() is { Length: > 0 } named ? named : null;
        string zip = Path.Combine(Path.GetTempPath(), $"ghostshow-{Guid.NewGuid():N}.zip");
        try
        {
            var (error, showName) = await await _host.InvokeAsync(() => _host.Control.ZipShowAsync(name, zip));
            if (error is not null)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(error, context.RequestAborted);
                return;
            }
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName($"{showName}.zip");
            context.Response.ContentType = "application/zip";
            context.Response.Headers.ContentDisposition = disposition.ToString();
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.SendFileAsync(zip, context.RequestAborted);
        }
        finally
        {
            try
            {
                File.Delete(zip);
            }
            catch (IOException)
            {
                // Still being read by a request that went: the temp folder is tidied eventually.
            }
        }
    }

    /// <summary>The paired device asking, if it's an editor; otherwise answers why not (401, 403) and gives null.</summary>
    async Task<PairedDevice?> EditorAsync(HttpContext context)
    {
        if (Pairing.Find(context.Request.Query["token"]) is not { } device)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new JsonObject { ["error"] = "Not paired with this show computer." }, context.RequestAborted);
            return null;
        }
        if (device.Role != RemoteRole.Editor)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new JsonObject { ["error"] = "This device is an operator: it can run the show but not change it." }, context.RequestAborted);
            return null;
        }
        Pairing.Seen(device);
        return device;
    }
}
