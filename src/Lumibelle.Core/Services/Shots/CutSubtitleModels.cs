using System.Security.Cryptography;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

internal static class CutSubtitleModels
{
    private sealed record Model(string Repository, string Revision, string File, long Bytes, string Sha256);

    private const string WhisperRevision = "5359861c739e955e79d9a303bcbc70fb988958b1";
    private static readonly Model English = new("ggerganov/whisper.cpp", WhisperRevision, "ggml-small.en-q5_1.bin", 190098681,
        "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30");
    private static readonly Model Multilingual = new("ggerganov/whisper.cpp", WhisperRevision, "ggml-small-q5_1.bin", 190085487,
        "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb");
    private static readonly Model Voice = new("ggml-org/whisper-vad", "9ffd54a1e1ee413ddf265af9913beaf518d1639b", "ggml-silero-v6.2.0.bin", 885098,
        "2aa269b785eeb53a82983a20501ddf7c1d9c48e33ab63a41391ac6c9f7fb6987");
    private static readonly HttpClient Http = new();

    internal static async Task<(string Speech, string Voice)> EnsureAsync(string directory, bool english, CancellationToken ct)
    {
        var speech = english ? English : Multilingual;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            Directory.CreateDirectory(directory);
            await EnsureFileAsync(directory, speech, timeout.Token).ConfigureAwait(false);
            await EnsureFileAsync(directory, Voice, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException ||
            e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new WorkspaceStoreException("Could not prepare the local subtitle models. Check your connection and free disk space, then retry.", e);
        }
        return (speech.File, Voice.File);
    }

    private static async Task EnsureFileAsync(string directory, Model model, CancellationToken ct)
    {
        var path = Path.Combine(directory, model.File);
        if (File.Exists(path) && await IsValidAsync(path, model, ct).ConfigureAwait(false)) return;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using var response = await Http.GetAsync($"https://huggingface.co/{model.Repository}/resolve/{model.Revision}/{model.File}",
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = File.Create(temporary))
            {
                var buffer = new byte[65536];
                int count;
                while ((count = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (output.Length + count > model.Bytes) throw new IOException("Unexpected subtitle model size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                }
            }
            if (!await IsValidAsync(temporary, model, ct).ConfigureAwait(false))
                throw new IOException("The downloaded subtitle model did not match its checksum.");
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<bool> IsValidAsync(string path, Model model, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        return input.Length == model.Bytes &&
            Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false))
                .Equals(model.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
