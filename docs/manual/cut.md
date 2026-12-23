# Cut studio

Open **Cut** in a project to assemble saved takes into one sequence. Cut editing requires no AI generation or media copying.

## Choose takes

Use **Choose takes…** to assemble saved takes. Existing clips default to replacement in place; new shots are inserted in shot order without rearranging your existing clips. Choose **Add another clip** explicitly to repeat a shot.

For quick alternatives, select a timeline clip and use the **Take** dropdown or previous/next take buttons above the viewer. A direct refinement or its source keeps the trim when both have the same number of frames and frame rate. Other swaps use the full replacement and require removing picture inserts first. Undo restores the previous take and trim. Shot-level production selections remain intact.

## Use refinements

Choose **Use refinements…** after rendering. Review the proposed take for each source and choose **Keep current** for anything you want to leave alone. **Latest refinements** chooses the newest matching child of each exact take. A higher resolution alternative from a different performance will not qualify. **Switch takes** changes every use of the chosen takes together, including repeats and picture inserts. One Undo reverses the operation.

After reopening the project, **Source takes** offers each available direct original. The changes preserve the current edit, including any new trims you made. No clips stretch or move. A matching frame count does not guarantee matching action. Check the first and last words, pauses and any sound cues near an edit. Video refinement and latent Rework generate new sound. Latent Refine keeps the existing sound.

## Picture inserts

Select the clip that supplies the sound. Open **Picture inserts**, choose a picture source, enter the first and last source frames and choose **Place at**. All three are one-based frame numbers. The destination is measured from the beginning of the untrimmed soundtrack take. The insert keeps its source length. It must fit the take, use the same frame rate and avoid other inserts. A trim can hide an insert without deleting it. **Edit** and **Remove** work on individual inserts. Subtitles continue to follow the underlying sound.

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
