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
        var cues = CutSubtitles.Align(phrases, "0\n00:00:00,020 --> 00:00:01,000\nNo?\n\n",
            "VAD detected 1 segments, start: 700 ms, end: 1090 ms (buffer: 1440 ms)", 6.5);

        Assert.Collection(cues, cue =>
        {
            Assert.Equal("No?", cue.Text);
            Assert.False(cue.Estimated);
            Assert.Equal(.7, cue.Start, 3);
            Assert.Equal(1.6, cue.End, 3);
        }, cue =>
        {
            Assert.Equal("I'm quite sure.", cue.Text);
            Assert.True(cue.Estimated);
            Assert.Equal(1.6, cue.Start, 3);
            Assert.Equal(6.5, cue.End, 3);
        });
    }

    [Fact]
    public void CueOnsetsUseVoiceAfterThePreviousRecognitionBuffer()
    {
        var cues = CutSubtitles.Align(["Rest.", "Breathe."],
            "0\n00:00:00,000 --> 00:00:01,010\nRest.\n\n1\n00:00:01,010 --> 00:00:02,020\nBreathe.\n\n",
            "VAD detected 1 segments, start: 200 ms, end: 1000 ms\n" +
            "VAD detected 1 segments, start: 500 ms, end: 1000 ms", 2.5);

        Assert.All(cues, cue => Assert.False(cue.Estimated));
        Assert.Equal(new[] { .2, 1.5 }, cues.Select(cue => cue.Start));
    }

    [Fact]
    public void DialogueStaysInOrderWhenTheConfirmedCuesLeaveNoGap()
    {
        var cues = CutSubtitles.CompleteTimings(["Wait.", "Listen.", "Look!"],
            [new(0, 1.5, "Wait.", 1.4), null, new(1.5, 3, "Look!", 2.8)], 3);

        Assert.All(cues, cue => Assert.True(cue.Estimated));
        Assert.Equal(new[] { "Wait.", "Listen.", "Look!" }, cues.Select(cue => cue.Text));
        Assert.Equal(new[] { 0d, 1d, 2d }, cues.Select(cue => cue.Start));
        Assert.Equal(3, cues[^1].End);
    }

    [Fact]
    public void SavedDialogueFillsTheClipWhenAudioTimingIsUnavailable()
    {
        var cues = CutSubtitles.Align(["Do you know many of the people round here?"], "", "", 3.75);
        var cue = Assert.Single(cues);
        Assert.Equal("Do you know many of the people round here?", cue.Text.Replace('\n', ' '));
        Assert.True(cue.Estimated);
        Assert.Equal(0, cue.Start);
        Assert.Equal(3.75, cue.End);
    }

    [Fact]
    public void TrimDropsRemovedSpeechIncludingItsReadabilityHoldAndRebasesTheKeptCue()
    {
        var cues = CutSubtitles.Align(["Wait.", "Listen.", "Go!"],
            "0\n00:00:00,600 --> 00:00:01,000\nWait.\n\n1\n00:00:01,400 --> 00:00:02,800\nListen.\n\n" +
            "2\n00:00:03,000 --> 00:00:03,500\nGo!\n\n", "", 4);

        var kept = Assert.Single(CutSubtitles.ForClip(cues, new("take.mp4", 24, 72, 24), 2, 5));
        Assert.False(kept.Estimated);
        Assert.Equal("Listen.", kept.Text);
        Assert.Equal(5.4, kept.Start, 3);
        Assert.Equal(7, kept.End);
    }

    [Fact]
    public void TrimKeepsPartialSpeechWithinTheRenderedFramesAndExcludesEstimatesOutsideTheClip()
    {
        var cues = CutSubtitles.Align(["Wait.", "Listen.", "Go!"], "0\n00:00:02,000 --> 00:00:04,000\nListen.\n\n", "", 6);
        var kept = Assert.Single(CutSubtitles.ForClip(cues, new("take.mp4", 60, 84, 24), .98, 0));
        Assert.Equal("Listen.", kept.Text);
        Assert.False(kept.Estimated);
        Assert.Equal(0, kept.Start);
        Assert.Equal(.98, kept.End, 3);
    }

    [Fact]
    public void EstimatesAreDistributedAcrossTheTakeBeforeTrimming()
    {
        var cues = CutSubtitles.Align(["Wait.", "Listen."], "", "", 4);
        var kept = Assert.Single(CutSubtitles.ForClip(cues, new("take.mp4", 48, 96, 24), 2, 0));
        Assert.True(kept.Estimated);
        Assert.Equal("Listen.", kept.Text);
        Assert.Equal(0, kept.Start);
        Assert.Equal(2, kept.End);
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
