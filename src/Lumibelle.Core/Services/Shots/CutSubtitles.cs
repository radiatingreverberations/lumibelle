using System.Globalization;
using System.Text.RegularExpressions;
using lumibelle.Models;

namespace lumibelle.Services.Shots;

public enum CutSubtitleMode { Off, Selectable, BurnedIn }
public enum CutSubtitleSize { Small, Standard, Large }
public sealed record CutSubtitleOptions(CutSubtitleMode Mode, CutSubtitleSize Size = CutSubtitleSize.Standard);
public sealed record CutSubtitleResult(int CueCount, string? Notice);

// End includes the extra time allowed for reading. Estimated cues have no measured speech end.
internal sealed record CutSubtitleCue(double Start, double End, string Text, double? SpeechEnd = null)
{
    public bool Estimated => SpeechEnd is null;
}
internal sealed record CutSubtitleTrack(string File, string Language, CutSubtitleOptions Options)
{
    public const string FileName = "cut-subtitles.srt";

    public string BurnInFilter
    {
        get
        {
            var size = Options.Size switch { CutSubtitleSize.Small => 14, CutSubtitleSize.Large => 21, _ => 17 };
            return $"subtitles={FileName}:force_style='FontName=Arial,FontSize={size},PrimaryColour=&H00FFFFFF," +
                "OutlineColour=&H00000000,Outline=1.5,Shadow=0,Alignment=2,MarginV=18,MarginL=26,MarginR=26'";
        }
    }
}

internal static partial class CutSubtitles
{
    private sealed record Word(string Text, double Start, double End);
    private sealed record VoiceWindow(double Offset, double Start, double End);

    internal static string[] Phrases(IEnumerable<ShotDialogue> dialogue) =>
        dialogue.SelectMany(line => SentenceEnd().Split(Whitespace().Replace(line.Text.Trim(), " ")))
            .Where(text => !Parenthetical().IsMatch(text) && Terms(text).Length > 0)
            .SelectMany(PhraseLengths).ToArray();

    internal static CultureInfo? Language(IEnumerable<ShotDialogue> dialogue)
    {
        var languages = dialogue.Where(line => Phrases([line]).Length > 0)
            .Select(line => line.Language.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (languages.Length != 1 || languages[0].Length == 0) return null;
        var name = languages[0].Split(" (", 2)[0];
        return CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(culture =>
            name.Equals(culture.EnglishName, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(culture.Name, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(culture.ThreeLetterISOLanguageName, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<CutSubtitleCue> Align(
        IReadOnlyList<string> phrases, string recognition, string diagnostics, double duration)
    {
        var words = Recognition().Matches(recognition).SelectMany(match =>
            Terms(match.Groups[3].Value).Select(text => new Word(text, Seconds(match.Groups[1].Value), Seconds(match.Groups[2].Value))))
            .ToArray();
        var windows = VoiceWindows(diagnostics);
        var matches = new CutSubtitleCue?[phrases.Count];
        var cursor = 0;
        var previousIndex = -1;
        for (var i = 0; i < phrases.Count; i++)
        {
            var expected = Terms(phrases[i]);
            var startIndex = Match(words, expected, cursor);
            if (startIndex < 0) continue;
            cursor = startIndex + expected.Length;
            var start = words[startIndex].Start;
            var end = words[cursor - 1].End;
            // Whisper can assign the opening word to the start of the buffer, before the voice.
            // Token times can straddle the audio buffer boundary between adjacent transcriptions.
            var window = windows.LastOrDefault(window => start + .03 >= window.Offset &&
                start < window.End && end > window.Start);
            if (window is not null) start = Math.Max(start, window.Start);
            if (start >= duration || end <= start) continue;
            var speechEnd = Math.Min(duration, end);
            end = Math.Min(duration, Math.Max(end + .22, start + .9));
            if (previousIndex >= 0 && matches[previousIndex] is { } previous && previous.End > start)
            {
                // A following phrase may interrupt the readability hold of the previous cue.
                if (start <= previous.Start) continue;
                matches[previousIndex] = previous with { End = start };
            }
            matches[i] = new(start, end, Wrap(phrases[i]), speechEnd);
            previousIndex = i;
        }
        return CompleteTimings(phrases, matches, duration);
    }

    internal static IEnumerable<CutSubtitleCue> ForClip(IReadOnlyList<CutSubtitleCue> takeCues,
        CutExportSegment segment, double renderedDuration, double offset)
    {
        var start = segment.Start;
        var end = Math.Min(segment.EndFrameExclusive / segment.Fps, start + renderedDuration);
        foreach (var cue in takeCues)
        {
            // A readability hold alone must never bring back speech removed by a trim.
            if (cue.Start >= end || cue.End <= start || cue.SpeechEnd <= start) continue;
            yield return new(offset + (Math.Max(start, cue.Start) - start), offset + (Math.Min(end, cue.End) - start),
                cue.Text, cue.SpeechEnd is { } speechEnd ? offset + (Math.Min(end, speechEnd) - start) : null);
        }
    }

    internal static IReadOnlyList<CutSubtitleCue> CompleteTimings(
        IReadOnlyList<string> phrases, IReadOnlyList<CutSubtitleCue?> matches, double duration)
    {
        var cues = new List<CutSubtitleCue>(phrases.Count);
        for (var i = 0; i < phrases.Count;)
        {
            if (matches[i] is { } cue)
            {
                cues.Add(cue);
                i++;
                continue;
            }
            var first = i;
            while (i < phrases.Count && matches[i] is null) i++;
            var start = first == 0 ? 0 : matches[first - 1]!.End;
            var end = i == phrases.Count ? duration : matches[i]!.Start;
            var missing = phrases.Skip(first).Take(i - first).ToArray();
            if (end - start < missing.Sum(ReadingWeight))
            {
                // There is insufficient space between anchors. Re-time the take as a unit so every phrase appears.
                return Estimate(phrases, 0, duration).ToArray();
            }
            cues.AddRange(Estimate(missing, start, end));
        }
        return cues;
    }

    private static double ReadingWeight(string phrase) => Math.Max(.9, phrase.Length / 20d);

    private static IEnumerable<CutSubtitleCue> Estimate(IReadOnlyList<string> phrases, double start, double end)
    {
        var total = phrases.Sum(ReadingWeight);
        var position = start;
        double consumed = 0;
        for (var i = 0; i < phrases.Count; i++)
        {
            var phrase = phrases[i];
            consumed += ReadingWeight(phrase);
            var next = i == phrases.Count - 1 ? end : start + (end - start) * (consumed / total);
            yield return new(position, next, Wrap(phrase));
            position = next;
        }
    }

    internal static string Srt(IReadOnlyList<CutSubtitleCue> cues) => string.Concat(cues.Select((cue, i) =>
        $"{i + 1}\n{Stamp(cue.Start)} --> {Stamp(cue.End)}\n{cue.Text}\n\n"));

    private static double Seconds(string stamp) =>
        TimeSpan.ParseExact(stamp.Replace(',', '.'), @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture).TotalSeconds;

    private static string Stamp(double seconds) =>
        TimeSpan.FromMilliseconds(Math.Round(seconds * 1000)).ToString(@"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture);

    private static IReadOnlyList<VoiceWindow> VoiceWindows(string diagnostics)
    {
        var windows = new List<VoiceWindow>();
        double offset = 0;
        foreach (Match match in VoiceWindowLine().Matches(diagnostics))
        {
            var start = offset + double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 1000;
            var end = offset + double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / 1000;
            windows.Add(new(offset, start, end));
            offset = end;
        }
        return windows;
    }

    private static int Match(Word[] words, string[] expected, int cursor)
    {
        for (var i = cursor; i + expected.Length <= words.Length; i++)
        {
            var length = 0;
            while (length < expected.Length && words[i + length].Text == expected[length]) length++;
            if (length == expected.Length) return i;
        }
        return -1;
    }

    private static IEnumerable<string> PhraseLengths(string text)
    {
        while (text.Length > 73 && text.LastIndexOf(' ', 73) is > 0 and var split)
        {
            var clause = text.LastIndexOf(", ", split, StringComparison.Ordinal);
            if (clause >= 25) split = clause + 1;
            yield return text[..split];
            text = text[(split + 1)..];
        }
        yield return text;
    }

    private static string Wrap(string phrase)
    {
        if (phrase.Length <= 37) return phrase;
        var breaks = Enumerable.Range(1, phrase.Length - 1).Where(i => phrase[i] == ' ').ToArray();
        if (breaks.Length == 0) return phrase;
        var split = breaks.OrderBy(i => Math.Max(i, phrase.Length - i - 1) > 37)
            .ThenBy(i => phrase[i - 1] != ',').ThenBy(i => WeakLineEnding().IsMatch(phrase[..i]))
            .ThenBy(i => Math.Abs(2 * i + 1 - phrase.Length)).First();
        return phrase[..split] + "\n" + phrase[(split + 1)..];
    }

    private static string[] Terms(string text) => SpokenWord().Matches(text.Normalize())
        .Select(match => match.Value.Replace('’', '\'').ToLowerInvariant()).ToArray();

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"(?<=[.!?。！？])(?<!\bMr\.)(?<!\bMrs\.)(?<!\bMs\.)(?<!\bDr\.)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex SentenceEnd();
    [GeneratedRegex(@"^\**\([^)]*\)\**$")] private static partial Regex Parenthetical();
    [GeneratedRegex(@"\b(?:a|an|and|by|in|of|the|to)$", RegexOptions.IgnoreCase)] private static partial Regex WeakLineEnding();
    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:['’][\p{L}\p{M}\p{N}]+)*")] private static partial Regex SpokenWord();
    [GeneratedRegex(@"(?m)^\d+\r?\n(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\r?\n([^\r\n]+)")]
    private static partial Regex Recognition();
    [GeneratedRegex(@"VAD detected \d+ segments, start: (\d+) ms, end: (\d+) ms")]
    private static partial Regex VoiceWindowLine();
}
