using System.Collections.Concurrent;
using System.Net;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;

namespace lumibelle.Mcp;

public sealed class ReviewLinks
{
    private sealed record Link(Guid Project, string Kind, Guid Media, ReelFrameIdentity? Still, ImageCropRegion? Crop, ReelAudioExcerpt? Excerpt, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<Guid,Link> entries = new();
    public object Issue(HttpContext context, Guid project, string kind, Guid media, ReelFrameIdentity? still, ImageCropRegion? crop, ReelAudioExcerpt? excerpt)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in entries.Where(x => x.Value.Expires <= now)) entries.TryRemove(item.Key,out _);
        var token = Guid.NewGuid();
        var expires = now.AddMinutes(15);
        entries[token] = new(project, kind, media, still, crop, excerpt, expires);
        var request = context.Request;
        return new { download = $"{request.Scheme}://{request.Host}{request.PathBase}/review-media/{token:D}", expires, excerpt };
    }

    public static void Map(WebApplication app) => app.MapGet("/review-media/{token:guid}", async (
        Guid token, HttpContext http, ReviewLinks links, IAgentAccessStore access, IReferenceVideoStore videos,
        IVoiceStore voices, IShotStore shots, IAiSettingsStore settings, ReviewMedia review, CancellationToken ct) =>
    {
        if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
            !links.entries.TryGetValue(token,out var link) || link.Expires <= DateTimeOffset.UtcNow ||
            !(await access.StateAsync(ct)).Enabled) return Results.NotFound();
        AssetMedia? item = link.Still is { } frame ? await videos.OpenFrameAsync(link.Project,frame,(await settings.LoadAsync(ct)).H3,ct) :
            link.Kind switch {
                "reel" => await videos.OpenAsync(link.Project,link.Media,ct),
                "take" => await shots.OpenAsync(link.Project,link.Media,ShotTrashKind.Take,ct:ct),
                "voice" or "recording" => await voices.OpenVoiceAsync(link.Project,link.Media,ct:ct),
                _ => null
            };
        http.Response.Headers.CacheControl = "private, no-store";
        if (item == null) return Results.NotFound();
        if (link.Crop == null && link.Excerpt == null)
            return Results.Stream(item.Content, item.ContentType, enableRangeProcessing: true);
        await using (item)
        {
            return link.Excerpt is { } excerpt
                ? Results.File(await review.VoiceExcerptAsync(item.Content, excerpt, ct), "audio/wav", enableRangeProcessing: true)
                : Results.File(await ReviewMedia.CroppedKeyframeAsync(item.Content, link.Crop!, ct), "image/png");
        }
    });
}
