using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

public sealed partial class ProductionMediaTools
{
    public async Task ExportCutAsync(IReadOnlyList<CutExportSegment> segments, string target, H3Settings settings, CancellationToken ct)
        => await ExportCutAsync(segments, target, settings, new(CutSubtitleMode.Off), "", ct).ConfigureAwait(false);

    public async Task<CutSubtitleResult> ExportCutAsync(IReadOnlyList<CutExportSegment> segments, string target, H3Settings settings,
        CutSubtitleOptions subtitles, string modelDirectory, CancellationToken ct)
    {
        if (subtitles.Mode != CutSubtitleMode.Off)
        {
            segments = segments.Select(segment => segment with { Source = Path.GetFullPath(segment.Source), Pictures = segment.Pictures.Select(p => p with { Source = Path.GetFullPath(p.Source) }).ToArray() }).ToArray();
            target = Path.GetFullPath(target);
            modelDirectory = Path.GetFullPath(modelDirectory);
        }
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var sources = new Dictionary<string, VideoFileInfo>(comparer);
        foreach (var source in segments.SelectMany(s => s.Pictures.Select(p => p.Source).Append(s.Source)).Distinct(comparer))
            sources[source] = await VideoInfoAsync(source, settings, ct).ConfigureAwait(false);
        var plan = CutExportPlan.Create(segments, sources, target);
        var result = new CutSubtitleResult(0, null);
        string? workingDirectory = null;
        if (subtitles.Mode != CutSubtitleMode.Off)
        {
            var (cues, language, notice) = await PrepareCutSubtitlesAsync(segments, sources, settings.Ffmpeg, subtitles.Mode,
                modelDirectory, plan.Fps, ct).ConfigureAwait(false);
            result = new(cues.Count, notice);
            if (cues.Count > 0)
            {
                workingDirectory = Path.GetDirectoryName(Path.GetFullPath(target))!;
                var file = Path.Combine(workingDirectory, CutSubtitleTrack.FileName);
                await File.WriteAllTextAsync(file, CutSubtitles.Srt(cues), new UTF8Encoding(false), ct).ConfigureAwait(false);
                plan = CutExportPlan.Create(segments, sources, target, new(file, language, subtitles));
            }
        }
        await RunCutEncoderAsync(settings.Ffmpeg, plan.Arguments, plan.FilterGraph, ct, workingDirectory).ConfigureAwait(false);
        return result;
    }

    private static async Task<(IReadOnlyList<CutSubtitleCue> Cues, string Language, string? Notice)> PrepareCutSubtitlesAsync(
        IReadOnlyList<CutExportSegment> segments, IReadOnlyDictionary<string, VideoFileInfo> sources, string executable,
        CutSubtitleMode mode, string modelDirectory, double fps, CancellationToken ct)
    {
        var dialogue = segments.Select(segment => CutSubtitles.Phrases(segment.Dialogue)).ToArray();
        if (dialogue.All(phrases => phrases.Length == 0))
            return ([], "und", "The selected clips have no saved dialogue for subtitles.");

        var languages = segments.Select(segment => CutSubtitles.Language(segment.Dialogue)).ToArray();
        var spokenClips = Enumerable.Range(0, segments.Count)
            .Where(i => dialogue[i].Length > 0 && sources[segments[i].Source].HasAudio).ToArray();
        var (exit, error, filters) = await RunEncoderOnceAsync(executable, ["-hide_banner", "-filters"], ct,
            captureOutput: true).ConfigureAwait(false);
        if (exit != 0) throw new WorkspaceStoreException($"Could not check FFmpeg's subtitle support. {error.Trim()}");
        if (mode == CutSubtitleMode.BurnedIn && !filters.Contains(" subtitles ", StringComparison.Ordinal))
            throw new WorkspaceStoreException("Burned-in subtitles need an FFmpeg build with libass. Set its path in Video models.");

        (string Speech, string Voice)? models = null;
        if (spokenClips.Length > 0 && filters.Contains(" whisper ", StringComparison.Ordinal))
        {
            var english = spokenClips.All(i => languages[i]?.TwoLetterISOLanguageName == "en");
            try { models = await CutSubtitleModels.EnsureAsync(modelDirectory, english, ct).ConfigureAwait(false); }
            catch (WorkspaceStoreException) when (!ct.IsCancellationRequested)
            {
                // Saved dialogue is enough to complete this export when audio timing is unavailable.
            }
        }

        var cues = new List<CutSubtitleCue>();
        var cueLanguages = new HashSet<string>();
        var estimatedClips = new List<int>();
        long offsetFrames = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var segment = segments[i];
            var start = offsetFrames / fps;
            var length = segment.RenderedFrames(fps);
            offsetFrames += length;
            if (dialogue[i].Length == 0) continue;
            // The saved dialogue belongs to the whole take. Estimate missing words there, before applying the cut.
            var source = sources[segment.Source];
            var takeDuration = source.Frames / segment.Fps;
            var recognition = "";
            var diagnostics = "";
            if (models is { } speech && source.HasAudio)
            {
                var spokenLanguage = languages[i]?.TwoLetterISOLanguageName == "en" ? "en" : "auto";
                var filter = "asetpts=PTS-STARTPTS,aresample=48000:async=1:first_pts=0," +
                    $"atrim=duration={CutExportPlan.N(takeDuration)},apad=pad_dur=0.75," +
                    $"whisper=model={speech.Speech}:language={spokenLanguage}:queue=30:use_gpu=false:" +
                    $"vad_model={speech.Voice}:vad_min_silence_duration=0.25:destination='pipe\\:1':format=srt:max_len=1";
                var (code, log, words) = await RunEncoderOnceAsync(executable,
                    ["-hide_banner", "-loglevel", "info", "-nostats", "-nostdin", "-xerror", "-filter_threads", "4", "-i", segment.Source,
                        "-map", "0:a:0", "-af", filter, "-f", "null", "-"],
                    ct, modelDirectory, captureOutput: true).ConfigureAwait(false);
                if (code == 0) (recognition, diagnostics) = (words, log);
            }
            var timed = CutSubtitles.Align(dialogue[i], recognition, diagnostics, takeDuration);
            var kept = CutSubtitles.ForClip(timed, segment, length / fps, start).ToArray();
            if (kept.Length == 0) continue;
            if (kept.Any(cue => cue.Estimated)) estimatedClips.Add(segment.ClipNumber);
            cueLanguages.Add(languages[i]?.ThreeLetterISOLanguageName ?? "und");
            cues.AddRange(kept);
        }
        if (cues.Count == 0) return ([], "und", "No subtitle cues remain within the selected clip trims.");
        var notice = estimatedClips.Count == 0 ? null : "Used estimated subtitle timing in " +
            $"clip{(estimatedClips.Count == 1 ? "" : "s")} {string.Join(", ", estimatedClips)}.";
        return (cues, cueLanguages.Count == 1 ? cueLanguages.Single() : "und", notice);
    }

    // Full cuts are not short preview utilities. Their lifetime is controlled by the
    // caller (Cancel, navigation or application shutdown), not Run's two-minute limit.
    private static async Task RunCutEncoderAsync(string executable, IReadOnlyList<string> arguments, string filterGraph,
        CancellationToken ct, string? workingDirectory = null)
    {
        ct.ThrowIfCancellationRequested();
        var script = Path.Combine(Path.GetTempPath(), "lumibelle-cut-" + Guid.NewGuid().ToString("N") + ".filter");
        try
        {
            await File.WriteAllTextAsync(script, filterGraph, new UTF8Encoding(false), ct).ConfigureAwait(false);
            var run = arguments.Select(a => a.Replace("{filter-script}", script, StringComparison.Ordinal)).ToArray();
            var (exit, error, _) = await RunEncoderOnceAsync(executable, run, ct, workingDirectory).ConfigureAwait(false);
            // FFmpeg before 7.0 has no "-/option" file syntax: ask once more with the option it does know.
            if (exit != 0 && CutExportPlan.RejectsFilterScriptOption(error) && run.Contains(CutExportPlan.FilterScriptOption))
                (exit, error, _) = await RunEncoderOnceAsync(executable,
                    run.Select(a => a == CutExportPlan.FilterScriptOption ? CutExportPlan.LegacyFilterScriptOption : a).ToArray(),
                    ct, workingDirectory).ConfigureAwait(false);
            if (exit != 0) throw new WorkspaceStoreException($"Cut export failed (FFmpeg exit {exit}). {error.Trim()}");
        }
        finally
        {
            try { File.Delete(script); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<(int Exit, string Error, string Output)> RunEncoderOnceAsync(
        string executable, IReadOnlyList<string> arguments, CancellationToken ct, string? workingDirectory = null, bool captureOutput = false)
    {
        if (workingDirectory is not null && executable.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
            executable = Path.GetFullPath(executable);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = captureOutput,
            WorkingDirectory = workingDirectory ?? "", StandardErrorEncoding = Encoding.UTF8
        };
        if (captureOutput) start.StandardOutputEncoding = Encoding.UTF8;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception e)
        {
            throw new WorkspaceStoreException("FFmpeg could not be started. Check its executable path in Video models.", e);
        }
        var diagnostic = captureOutput ? process.StandardError.ReadToEndAsync() : ReadErrorTailAsync(process.StandardError);
        var output = captureOutput ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var error = await diagnostic.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return (process.ExitCode, error, await output.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            // Observe the redirected stream even after cancellation; do not leave an
            // unobserved read task holding a pipe or replace a useful renderer error.
            await diagnostic.ConfigureAwait(false);
            await output.ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadErrorTailAsync(StreamReader reader)
    {
        const int maximum = 4096;
        var tail = new StringBuilder(maximum);
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > maximum) tail.Remove(0, tail.Length - maximum);
        }
        return tail.ToString();
    }
}
