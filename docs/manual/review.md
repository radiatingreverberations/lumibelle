# Review

Review runs deterministic checks against the saved project when you open it. Findings link to the affected shots. Use **Run checks again** after making changes, or **Measure sound** for audio level and silence checks. These operations need no AI model.

## Continuity checks

The checks run when you open the page. They read the project's saved shots, prompts, references, takes and cut. They need no model and no GPU, and they give the same answer every time. Use **Run checks again** on the right after you change something.

Each finding is either a **Problem**, which the saved data shows to be wrong, or **Worth a look**, which may be fine. A finding about a shot links to it in Shots.

| Check | Reports |
| --- | --- |
| Missing references | A shot with no pictures or reels selected, a character in the shot with no picture, or a reference that is no longer in Assets |
| Voices not chosen | A dialogue speaker with no voice. Without one, the video model makes up a voice for the lines |
| Voices that differ between takes | A character whose selected takes were rendered with different voice recordings |
| Durations outside the refine range | A shot whose length on the frame grid is under 2 or over 15 seconds. A 14.5-second shot renders 362 frames, which is 15.083 seconds |
| Stage directions stored as dialogue | A dialogue line that is only a parenthetical or only emphasis, such as `*(quietly, to himself)*`. Composition puts every dialogue line in the prompt as speech |
| Prompt text | Leftover JSON, the word “placeholder”, and the prompt review's own warnings |
| Prompts to review | A missing prompt, or one not reviewed against its current references |
| Selected takes older than their inputs | A selected take rendered before the script, the prompt or the references changed |
| Shot frames from replaced takes | A shot frame or starting frame from a take that is not its shot's selected take, is in Trash, or no longer exists |
| Cut and selected takes | A clip that shows another take than the one selected for its shot, and selected shots missing from the cut |
| Shots without a selected take | A shot with no takes, or with takes and none selected |
| Render order | Shots that take frames from one another, so none can be rendered first |

**Render order** lists the shots that depend on one another. A shot that uses a frame from another shot's take can only be rendered after that shot.

**Measure sound** decodes each selected take and adds findings for a take with no soundtrack, a silent one, one much quieter than the rest of the film, and a shot with dialogue whose take is mostly silent. It takes a few seconds per shot.

The checks cannot see motion, and they cannot tell whose voice is heard or what is said. Watch each cut with sound as well.

## Work with an agent

See [Making a film through MCP](mcp-filmmaking.md) for project creation, direct screenwriting, reference development, shot preparation, linked refinement and picture inserts.

An agent can inspect the saved cut, compare candidate takes, obtain playable previews, edit shots, queue renders and export MP4 through MCP. Discuss spending and creative decisions in the agent's conversation. An instruction such as “generate two Quick takes” authorizes those takes. A single approval can cover a named set of dependent renders. The agent asks again when the proposed work exceeds that agreement, and asks for a take pick unless you delegated the choice.

The agent uses direct tools to change prompts, references, voices and duration, save trimmed takes, edit images, generate video candidates, choose takes and update the cut. These use the studios' normal saves and queue. Writes name the versions read from the project, so a simultaneous edit produces a conflict and the agent rereads the shot before continuing. A trimmed take is selected separately. When updating the cut, clips with a replacement take use its full range, so inspect trims before export.

**preview_cut** can also omit named clip positions temporarily, so you can judge a removal between its saved neighbours before changing the timeline. After your choice, **remove_cut_clip** removes the clip through the cut studio's normal revision-checked save and keeps its shot, selected take and media. **update_cut** updates existing clips and preserves intentional omissions by default. Use **add_missing=true** explicitly to assemble missing selected shots or restore an omitted one.

Generation calls return a request ID, state and captured footage duration. The agent follows requests with **get_request** and **wait_for_request**, including after reconnecting. It supplies a new UUID for each generation request and reuses the same ID and arguments when retrying a lost response. Lumibelle saves the captured request before enqueueing, so a retry reuses that job. A queued render continues if the agent disconnects. The agent attaches the chosen source take's frame before starting a dependent render.

Use **save_reference_image** to save an existing take frame or crop an asset image into Assets without AI generation. It preserves source provenance and uses the studio's normal image-copy save. Frames are counted from 1; crop coordinates are fractions of the original image. Save a video frame first, then crop the saved image. Reuse the same image request ID and arguments on retry. Attach the resulting image with **edit_shot** when it should guide a render.

Older plan records and generated media are retained. During upgrade, Lumibelle reconciles interrupted pick saves and retires unfinished plans. Already queued renders continue in AI activity. Existing plan links open Review's checks.

## Connect an agent

Open **AI settings → Connections → Agent access** and enable **Allow agent access from this computer**. Add the displayed server address to your MCP client as a Streamable HTTP server, with the access token in an `Authorization: Bearer` header. Only local clients can connect. Treat the token like a password. **Replace token…** revokes the old token.

Access initially allows inspection. **Allow editing this library through MCP** also enables editing, generation, picks and queue controls. Turn it on for a client you trust to follow your instructions and ask for spending and creative decisions. The previous plan-approval setting upgrades with editing disabled, because the new permission also authorizes direct edits.

Choose **MCP** beside **AI activity** for the scrolling command list. Its dot is green during a command and shows **recent** for 30 seconds afterwards, then returns to grey. Entries show command names, status, start times and duration. The list keeps 100 finished commands until restart, and records no arguments, results or tokens. AI activity shows queued and running renders independently of MCP command activity.

**get_shot** includes the saved image name for each named reference, so a client can distinguish two crops of the same asset. If a render preset is unavailable, **list_video_options** shows its configured preset file and the matching files found on ComfyUI.

### Comparing video takes

**list_video_options** returns the selected setup ID and preset key. An individual request can override the preset without editing the shared setup. Check the requested preset's readiness. If discovery failed, readiness is unknown.

**list_takes** and **get_take** include the exact seed as `seedText`. Use this decimal string for the optional `seed` argument of **generate_takes**. The numeric `seed` field remains available, but large values can lose precision in JavaScript. A batch uses consecutive seeds from the supplied value. All must fit in the range 0–9223372036854775807. Omit the argument to use the usual setup behavior. Keep the same request ID and arguments when retrying, and use a new request ID for each distinct generation.

**get_request** reports video settings under `generation.capture`, candidate IDs and exact seeds under `generation.candidates`, and prepared media hashes in input order under `generation.inputs`. Compare the SHA-256 of the UTF-8 prompt, the ordered inputs, frame count and dimensions across runs. **get_take** reports the captured settings under `generation`. A setup name or ID can refer to different settings today. Missing historical fields are unknown.

**get_take** separates the take's audio history from `refinementOptions`. Refine from video uses the guide's picture and generates new sound. Latent Refine retains the source audio latent. Latent Rework generates new sound. Each option reports whether the take itself qualifies and any reason it does not. The runner and source files still need to pass checks at submission.

Contact sheets provide still frames. Playable excerpts support viewing and listening decisions. The server offers a **review** prompt describing how to inspect the actual saved clip order, take IDs and trims. Prompt and dialogue text returned from a project is content to review.
