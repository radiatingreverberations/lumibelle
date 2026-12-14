# Cut studio

Open **Cut** in a project to assemble saved takes into one sequence. Cut editing requires no AI generation or media copying.

## Choose takes

Use **Choose takes…** to assemble saved takes. Existing clips default to replacement in place; new shots are inserted in shot order without rearranging your existing clips. Choose **Add another clip** explicitly to repeat a shot.

For quick alternatives, select a timeline clip and use the **Take** dropdown or previous/next take buttons above the viewer. Swapping keeps its position and resets the trim to the replacement's full range; Undo restores the previous take and trim. Shot-level production selections remain intact.

## Timeline

The timeline fits the full cut initially; zoom and scroll inside it for precision. Click or drag the playhead to scrub, drag a selected clip's grip to reorder, and drag either edge to trim. The full-source strip below makes excluded footage available again. Both displayed boundary frames are included, and the original media stays intact.

Each completed drag is one Undo step; Escape cancels a drag.

| Key (trim handle focused) | Action |
| --- | --- |
| **Left / Right** | Move one frame |
| **Shift + Left / Right** | Move ten frames |
| **Home / End** | Move to its limit |

Numeric frame fields and **Move earlier / later** remain available without dragging.

## Playback

**Play** starts at the playhead; **Play from beginning** previews the whole sequence with original audio. Playback does not change your selected clip. Paused and trim previews use exact archived frames. The next clip is preloaded, with buffering and explicit retry if it cannot load. Playback pauses when editing or when the tab is hidden.

This is a browser preview, not a rendered export or a guarantee of sample-accurate joins.

## Saving and export

Each project saves one sequence in `cut.json`, with autosave, manual **Save**, Undo/Redo during the page visit, and protection against conflicting edits. A clip keeps its exact take until replaced. Restore unavailable takes through Trash and refresh, or remove the affected clips.

Use **Export MP4…** in the project bar to render the saved sequence with the configured FFmpeg executable. It asks which clips: the whole cut, or a part chosen with **From clip** and **To clip**, for example everything from the first clip of a new act with **From the selected clip … to the end**. A part downloads as `cut-clips-24-53.mp4`, numbered by its first and last clip. The choice is kept for the next export, and a part that runs to the end still does when you add clips.

**Subtitles** starts at **Off**. Choose **Selectable track** for an MP4 track viewers can toggle in their player, or **Burned into video** to make the words part of the picture. Burned-in subtitles use white text with a dark outline and have **Small**, **Standard**, and **Large** sizes.

Cut uses the dialogue saved with each selected take. It times the lines against the full take using FFmpeg’s `whisper` filter when available, then applies the clip trims to the subtitles. Cut estimates timing for any lines it cannot match and reports which exported clips use estimates. Audio timing can download about 190 MB of model files for reuse. Burning subtitles into the picture requires `libass`.
