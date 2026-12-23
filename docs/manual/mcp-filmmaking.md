# Making a film through MCP

A client can write the manuscript, adaptation, screenplay, direction and video prompts itself. The project is editable in the same studios as a film made by hand. Start with the [local connection and editing permission](review.md#work-with-an-agent). Rendering uses the application's configured workflows and queue. Limit model choices to local workflows when the production requires local generation.

## Saving and resuming

Read the current version before writing. If a studio changed the same document, reload it and merge the change. Use stable UUIDs for blocks, assets, looks, shots, lines, reel drafts, keyframes and cut clips. Generate a separate UUID for each new rendering operation. After a lost response, retry with the **same request_id and original arguments**, including the original versions. Changing inputs under the same ID is an error. For ordinary saves, reread the document after a lost response and compare its content before submitting another edit.

| What to save | Where to read the concurrency value |
| --- | --- |
| Project details or visual style | `get_project.fingerprint` and `revision`. Change details and style in separate calls. |
| Manuscript and adaptation direction | `get_source.sourceRevision` |
| Outline | `get_source.revision`, plus a new outline request ID |
| Full screenplay | `get_script.revision` |
| Coverage, strategies and environment views | `get_coverage.revision` and `scriptRevision` |
| Asset, image or voice | `get_project.assetsRevision` or `list_reels.revision` |
| Reel draft and render | Individual draft revision in `list_reels`, initially zero |
| Shot setup and selections | `get_shot.setup.version` and `shotsRevision`. An unbound shot uses version zero. |
| Ordered edit | `get_cut.revision` |

### Source to coverage

1. Call **create_project** with a name and a fresh request ID. That ID identifies the project. Set aspect, style, description and visual direction here or via **update_project**.
2. **save_source** accepts title, text and adaptation direction. **get_source** supports paging in UTF-16 code units. **save_outline** accepts a directly authored outline with acts and scenes. Each scene cites the manuscript with `sources: [1]`. The accepted outline is stored with its source fingerprint.
3. **save_script** takes the complete ordered blocks. Preserve block IDs across revisions. Use Act and Scene headings, Action, Character, Dialogue, Parenthetical or Transition. Use text or formatted spans. The script store keeps recovery history.
4. **save_scene** records a fresh strategy ID, scene ID, approach, dramatic and visual progression, audience information and spatial anchors. Use `apply_to` to change the strategy of specific existing shots. Earlier versions and rendered takes remain available.
5. **save_coverage** upserts shot plans identified by UUID and screenplay blocks. Include title, description, duration, cast, dialogue and direction. Use `direction.staging.framing` and `cameraMovement` for structured camera decisions. Send the complete resulting shot ID array as `order` when inserting or moving shots. Only explicitly named `remove` IDs are removed, subject to store validation.
6. **get_coverage** accepts inclusive shot numbers `first` and `last` across scenes. It separates planned direction, the working prompt and the selected take's captured prompt. For opening and closing stills use **get_scene_sheet** with `from` and `to` for up to twelve shots per call.

### Pictures, reels and audio

- **save_asset** creates or updates an asset, its description, preservation guidance and looks. **list_assets** distinguishes accepted images from pending candidates.
- **list_image_models** with `check_files=true` checks the current configuration. Check creation and editing separately. The response includes workflow keys, accepted reference counts, aspect ratios, resolutions and applicable H3 preset keys. File discovery alone cannot verify execution.
- **generate_images** creates local candidates from text. **edit_image** starts from a source image and optional ordered references. Pass a model explicitly when the library default is unsuitable. Follow **get_request**, inspect candidates with **get_asset_image**, and accept a candidate with **select_image**. This does not replace existing shots' pictures.
- **save_reel** accepts an owner, image, framing, duration, preset and resolution. A voice reel uses CharacterVoiceReference with a line and voice description. A custom prompt can replace native composition. **generate_reel** captures the saved draft revision. **list_reels** reports draft IDs, media, selected keyframes and voice assignments.
- **get_media** returns a temporary loopback URL. Use a take, reel, keyframe or voice ID. A reel also accepts a one-based frame number. Keyframes include saved crops. A voice returns the excerpt prepared for H3, and `kind=recording` returns the complete recording. Links expire after fifteen minutes or a server restart. Reissue links after reconnecting.
- **save_keyframes** replaces a reel's picks using one-based frames, names, notes and optional crops. **list_environment_views** returns image and keyframe identities with hashes. **save_environment_views** saves the selected view IDs and staging constraints against that source fingerprint. These are planning views. Only explicit shot bindings go into the render.
- **extract_voice** saves a one-to-fifteen-second excerpt of a character reel. Use `make_default` or **set_default_voice** to set the character mapping. **edit_shot** with SetVoice overrides one shot. Later changes to defaults leave previously captured inputs intact.

### Preparation and generation

**prepare_shot** binds coverage to the selected or specified generation setup and accepts ordered pictures, reels, keyframes and default voices. It works before the shot has been opened in a studio. Omitted bindings stay in place. A supplied list replaces that part of the setup. The six fields under `sections` are `subjectDefinitions`, `summary`, `retentionAnalysis`, `detailedDescription`, `overallSoundscape` and `nonDiegeticMusic`. Supply one passage before each dialogue line and one closing passage. Lumibelle inserts saved speech. Omitted music instructions default to no background music. Use `reviewed=true` to accept the resulting composition or inspect it and mark it reviewed separately.

Read **list_video_options** before **generate_takes**. Check **get_request** or **wait_for_request** after submission. See [comparing video takes](review.md#comparing-video-takes) for exact seed strings, captured settings and ordered hashes. **select_take** changes the shot's selection independently of the saved Cut. **get_coverage** exposes dependencies, waves, cycles and shared frames. Ready shots can be submitted while other shots wait for upstream media.

### Continuity pictures

**prepare_frame** returns metadata, the original PNG and the prepared PNG. The first call can omit the target shot. Example of the frame-specific arguments for a rectangular selection follows.

```json
{
  "frame": 91,
  "mode": "Masked",
  "strokes": [
    {
      "protect": false,
      "erase": false,
      "rectangle": true,
      "size": 0.02,
      "points": [{"x": 0.287, "y": 0.19}, {"x": 0.397, "y": 0.958}]
    }
  ]
}
```

Supply the project and source take. Coordinates and brush diameters are normalized to the whole frame. The optional crop uses x, y, width and height and is applied last. Original is the default. Masked paints opaque grey. Cleaned requires instructions and uses the configured local FLUX.2 Klein model, seed and edge blend. Pixels outside the selected area are retained. The model sees the complete source during cleanup. The mask controls compositing. A grey region is an ordinary visual input.

Repeat the arguments with the destination `shot`, expected setup version, shots revision and `preview_hash` to attach the exact result. The binding preserves the take, frame and recipe. Starting frames are separate. A content-addressed project cache allows identical preparations to be reused. A changed approved hash requires review. A new picture in Assets requires an explicit save.

### Linked refinement

New video refinements ask the model to match the first and last frames, pauses, camera movement, eyelines, timing and physical state. The motion guide is silent. The default prompt asks for synchronized new sound. Explicit `instructions` replace the default. Requests already queued keep their captured text when the default changes.

**refine_batch** captures a set of exact take IDs and a higher resolution. For a matched comparison supply `seeds` as an ordered array of decimal strings, one per take. Omit it for independent random seeds. Changing a seed requires a new request ID. It defaults to a held batch. Set `start_now=true` for immediate processing. **get_refinements** reports each dependency, job ID, adjustment, failure and result. **control_refinement** accepts start, pause or retry_failed. The batch leaves take selections unchanged. On an explicit retry, recoverable output transfers keep their request ID. A confirmed terminal render failure requires a new job. Read the updated item ID from the batch after retrying. The captured settings and seed stay the same.

With `use_refined_frames=true`, downstream pictures use the matching moment from the earlier refined take, including its normalized preparation. If the upstream result or cleanup fails, the adjustment records retention of the prepared draft. If that approved draft is also unavailable, resolve the input failure before retrying. Inspect the result hash and actual ordered image hashes in **get_request**. Video refinement regenerates audio. Latent Refine retains it and latent Rework regenerates it.

### Picture inserts and delivery

**get_cut_refinements** returns the saved revision and one entry per available source, including hidden inserts. Only direct children or the original with an identical frame count and rate in the same shot qualify. A different take of the same shot is a separate performance. To preview a finished batch, intersect its completed sourceId / resultId pairs with these choices. Pass `expected_revision` and `refinements` to **export_cut**. To audition trim changes after the switch, pass the same pairs and revision to **preview_cut** together with candidate frame ranges on the refined takes. The insert positions stay anchored to the untrimmed soundtrack. Use **apply_cut_refinements** to persist only the switches, or **save_cut** to include revised ranges. The shape for both calls is

```json
{
  "project": "Example",
  "expected_revision": 2,
  "refinements": [
    { "source": "56ffa676-160a-43bf-9081-687af4f268db", "target": "357157a7-6dcc-42f3-9141-e2ddaff090ba" }
  ]
}
```

All occurrences of the source change together, including inserts. Omitted sources stay in the edit. The operation never selects a take for the shot. Use the new revision and reverse the pairs to return to the original takes. If a save acknowledgment is lost, read **get_cut** first. A stale revision cannot reapply the switch. **update_cut** follows shot selections for main clips only. It also keeps the trim on a direct refinement.

**save_cut** takes the complete ordered clip list. Each clip has a stable id, take, first and last. Frames start at one and both ends are included. Each picture insert has a source take, first, last and destination. The destination is a frame in the **untrimmed soundtrack take**. For example, source frames 21 through 59 at destination 115 replace frames 115 through 153. Sound and subtitle timing still come from the underlying clip.

Inserts must fit the base take, use the same frame rate and never overlap. Trimming hides the portion outside the trim. Expanding it reveals that portion again. Omitting inserts preserves them on the same clip. Send an empty array to remove them. Clear and save inserts before replacing their soundtrack take with an unrelated performance. Restore missing media or remove its insert before export.

Use **get_cut**, **get_cut_sheet** and **export_cut** for the saved edit. **preview_cut** tries temporary omissions or candidates over a clip range. A candidate that is a matching direct refinement or its source inherits the trim and inserts. Other replacements below inserts require clearing the inserts first. Exports return temporary download URLs. The Cut studio can revise the same edit and export with subtitles.
