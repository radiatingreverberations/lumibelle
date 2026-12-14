using lumibelle.Models;
using lumibelle.Services.Shots;

namespace Lumibelle.Tests;

public sealed class CutExportSubtitleTests
{
    [Fact]
    public void CueStartsWithVoiceAndUnmatchedDialogueUsesRemainingClipTime()
    {
        var phrases = CutSubtitles.Phrases([
            new ShotDialogue { Text = "*(to herself)*" }, new ShotDialogue { Text = "No? I'm quite sure." }
        ]);
        var (cues, estimated) = CutSubtitles.Align(phrases, "0\n00:00:00,020 --> 00:00:01,000\nNo?\n\n",
            "VAD detected 1 segments, start: 700 ms, end: 1090 ms (buffer: 1440 ms)", 6.5);

        Assert.Collection(cues, cue =>
        {
            Assert.Equal("No?", cue.Text);
            Assert.Equal(.7, cue.Start, 3);
            Assert.Equal(1.6, cue.End, 3);
        }, cue =>
        {
            Assert.Equal("I'm quite sure.", cue.Text);
            Assert.Equal(1.6, cue.Start, 3);
            Assert.Equal(6.5, cue.End, 3);
        });
        Assert.Equal(1, estimated);
    }

    [Fact]
    public void CueOnsetsUseVoiceAfterThePreviousRecognitionBuffer()
    {
        var (cues, estimated) = CutSubtitles.Align(["Rest.", "Breathe."],
            "0\n00:00:00,000 --> 00:00:01,010\nRest.\n\n1\n00:00:01,010 --> 00:00:02,020\nBreathe.\n\n",
            "VAD detected 1 segments, start: 200 ms, end: 1000 ms\n" +
            "VAD detected 1 segments, start: 500 ms, end: 1000 ms", 2.5);

        Assert.Equal(0, estimated);
        Assert.Equal(new[] { .2, 1.5 }, cues.Select(cue => cue.Start));
    }

    [Fact]
    public void DialogueStaysInOrderWhenTheConfirmedCuesLeaveNoGap()
    {
        var (cues, estimated) = CutSubtitles.CompleteTimings(["Wait.", "Listen.", "Look!"],
            [new(0, 1.5, "Wait."), null, new(1.5, 3, "Look!")], 3);

        Assert.Equal(3, estimated);
        Assert.Equal(new[] { "Wait.", "Listen.", "Look!" }, cues.Select(cue => cue.Text));
        Assert.Equal(new[] { 0d, 1d, 2d }, cues.Select(cue => cue.Start));
        Assert.Equal(3, cues[^1].End);
    }

    [Fact]
    public void SavedDialogueFillsTheClipWhenAudioTimingIsUnavailable()
    {
        var (cues, estimated) = CutSubtitles.Align(["Do you know many of the people round here?"], "", "", 3.75);
        var cue = Assert.Single(cues);
        Assert.Equal("Do you know many of the people round here?", cue.Text.Replace('\n', ' '));
        Assert.Equal(1, estimated);
        Assert.Equal(0, cue.Start);
        Assert.Equal(3.75, cue.End);
    }

    [Fact]
    public void HonorificsStayWithTheNameInTheSamePhrase()
    {
        var phrases = CutSubtitles.Phrases([new ShotDialogue { Text = "Good afternoon, Mr. Nuttel. Come in." }]);
        Assert.Equal(new[] { "Good afternoon, Mr. Nuttel.", "Come in." }, phrases);
    }

    [Fact]
    public void SubtitleModesRenderOrMuxTheSameCueFile()
    {
        CutExportSegment[] clips = [new("take.mp4", 12, 36, 24)];
        var sources = new Dictionary<string, VideoFileInfo> { ["take.mp4"] = new(608, 352, 48, 24, true) };
        var track = new CutSubtitleTrack(CutSubtitleTrack.FileName, "eng", new(CutSubtitleMode.Selectable));
        var selectable = CutExportPlan.Create(clips, sources, "cut.mp4", track);
        var burnedIn = CutExportPlan.Create(clips, sources, "cut.mp4",
            track with { Options = new(CutSubtitleMode.BurnedIn, CutSubtitleSize.Large) });

        Assert.Equal(24, selectable.Frames);
        Assert.Equal(selectable.Frames, burnedIn.Frames);
        Assert.Contains("mov_text", selectable.Arguments);
        Assert.Contains("language=eng", selectable.Arguments);
        Assert.Contains("-disposition:s:0", selectable.Arguments);
        Assert.Contains("default", selectable.Arguments);
        Assert.DoesNotContain("subtitles=", selectable.FilterGraph);
        Assert.Contains("subtitles=cut-subtitles.srt:", burnedIn.FilterGraph);
        Assert.Contains("FontSize=21", burnedIn.FilterGraph);
        Assert.DoesNotContain("mov_text", burnedIn.Arguments);
    }
}
