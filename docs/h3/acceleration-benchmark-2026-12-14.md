# H3 dialogue on the RTX 3080 · 14 December 2026

**I would start with Orthfix Compact for this shot.** It kept the thin glasses,
asymmetric bob and round shoulder fittings close to the references, with a
convincing turn and a clean reading of both sentences. Hybrid retained the
flower-like detail on the brooches best. For a quick draft on the installed
INT8 base, Fusion Lite 4 gave a lively turn at low download cost. Fusion Lite
8 did not show a clear advantage on this example.

## What ran

The five requests used Lumibelle's production video workflow builder and the
[October dialogue case](promotion-feasibility-2026-10-30.md). The server was
ComfyUI 0.48.0 on the 10 GB RTX 3080. Each submission waited for an empty queue.
No server settings, production projects or saved model selections were changed.
The experiment used a separate input subfolder and unique output names.

- One locked medium close-up in a quiet room. The woman turns toward the
  camera and says “The package is here. We can leave now.”
- Seed 20261030, 608 × 352, 124 frames at 24 fps (5.167 seconds). The face,
  outfit and voice files matched the October request and the uploaded copies
  by SHA-256. The prompt, reference order and conditioning inputs were identical.
- The learned `qwen3vl_32b_minimax_h3_native_w4g128_w6protected_15.35gb.safetensors`
  encoder, INT8 ConvRot video VAE and FP32 audio VAE stayed fixed.
  No optional LoRAs, second pass, upscaling or motion guide.
- Hybrid and Orthfix used their complete checkpoints. Fusion and pDMD used
  the official pruned INT8 Ref2VA base and one adapter at strength 1. See
  [generation presets](generation-presets.md#complete-checkpoints-and-adapters)
  for the attention and sampling settings.
- SHA-256 verification passed for all four downloads before installation.
  A second check against the published hashes covered those four installed
  files, the existing INT8 base and the Hybrid control. The four downloads
  occupied 16.38 GiB in total. About 22 GiB remained free.

## Measured results

All five histories recorded success. Each MP4 decoded to 124 H.264 frames at
608 × 352 and 24 fps with 32 kHz stereo AAC audio lasting 5.167 seconds.
There were no out-of-memory errors or GPU changes.

| Preset in run order | Steps | Server time | Sampling loop | Sampled VRAM | Sampled system RAM |
| --- | ---: | ---: | ---: | ---: | ---: |
| ErosMax v1 Hybrid Compact | 8 | 77.62 s | ~31 s | 9.66 GiB | 41.09 GiB |
| Turbo Fusion Lite | 4 | 41.87 s | ~16 s | 9.37 GiB | 44.64 GiB |
| Turbo Fusion Lite | 8 | 41.96 s | ~33 s | 9.67 GiB | 43.41 GiB |
| ErosMax Orthfix Compact | 8 | 45.63 s | ~27 s | 9.67 GiB | 36.11 GiB |
| pDMD v6 | 4 | 41.27 s | ~16 s | 9.67 GiB | 43.63 GiB |

These are single observations with different cache states. Time runs from
ComfyUI's execution start to success. The control had no cached nodes and
paid for conditioning. The next four reused conditioning, including the
reference inputs. Fusion 8 also reused the base loader and sampler selector.
The sampling node ran for every clip. The progress logs show that Fusion 4
spent about half as long in the sampling loop as Fusion 8. The difference
was masked by time spent outside that loop. A repeated warm run would be
needed for a fair throughput comparison.

Memory figures are the largest total-minus-free readings from ComfyUI's
system statistics, polled about every three seconds. They include other use
of the device and Linux guest, and can miss brief peaks. The Hybrid load
reported unexpected `adaln_basis` and `adaln_mean` keys. Its VSA node
reported missing `to_gate_compress` layers and ran the fine stage without
the coarse branch. The other four runs logged no loading warnings.

## Viewing and listening notes

These are subjective observations from sampled frames and the complete audio
against the three references. I heard both sentences in the requested order
in every clip. There was no obvious music, cut, face swap or major breakup.
All five kept the bob, round glasses, high collar, white sleeves and gold-edged
armor. The framing excludes the boots and most of the outfit. The review
does not measure speaker identity or frame-level lip synchronization.

| Clip | Face, clothing and artifacts | Motion and voice |
| --- | --- | --- |
| Hybrid Compact | Soft skin detail and thin glasses. The round brooches retain the red floral pattern, with simplified gold trim. | Broad shoulder turn into a gentle head tilt. Measured, slightly fuller voice than the reference. Light rustle before speech. |
| Fusion Lite 4 | Recognizable expression and bob. Darker frames, bright teeth and angular fittings with single red stones. | Quick turn, small hair flick and a warm smile. Light, clear voice close in tone to the reference. A tap is audible before the line. |
| Fusion Lite 8 | Similar face and angular red fittings. More pronounced silver chest panels. | Starts farther around, with a smooth turn and more eyebrow and mouth emphasis. Bright reading close to the four-step version. |
| Orthfix Compact | Thin glasses and face shape track the reference well. Round gold fittings stay stable, each with a single red stone. Some fine skin detail is lost. | Smooth turn, subtle blink and a small nod between phrases. Soft, clear delivery with a longer pause and a clean finish. |
| pDMD v6 | Stronger facial contrast, conspicuous tooth highlights and a brief green reflection in the glasses. Angular shoulder fittings. Wooden doors appear at the edges. | Expressive brows and a quick turn. Clear, slightly more emphatic delivery, with a short thump at the start. |

The [original pDMD training target](https://github.com/ZeamoxWang/pdmd)
was the FL2VA/T2VA partition. This run establishes that the v6 conversion
could render this Ref2VA example. More identities, outfits, movement and
seeds would be needed to judge broader compatibility. Orthfix HQ received
CPU graph and identity tests only. Live H3 image editing was excluded because
this server lacked `ETN_LoadImageBase64`.

## Pika Turbo 2-step follow-up

**Useful for a quick motion and dialogue draft.** For this seed I still prefer
Orthfix Compact for a finished dialogue take and Fusion Lite 4 for a cleaner
draft. Pika had the shortest measured sampling loop.

| Trial | Server time | Sampling loop | Sampled VRAM | Sampled system RAM |
| --- | ---: | ---: | ---: | ---: |
| Pika H3 Flex Turbo 2-step Ref2VA | 16.41 s | ~8 s | 9.72 GiB | 44.71 GiB |

I used the [publisher's two-step draft adapter](https://huggingface.co/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/blob/dcacd93a50f714ba1cd61c7ca2cc5f65e9a1ec60/pika_h3_flex_turbo_2step_draft_ref2va.safetensors)
at strength 1 with Euler/simple, BasicGuider and video/audio shifts 12/3.
The trial reused the production-built Fusion 4 graph, changing only the adapter,
step count and output identifiers. It used the same official pruned INT8 base,
encoder, VAEs, references, prompt and seed. The 3,912,311,400-byte file
passed SHA-256 verification before installation. No custom nodes were added.

ComfyUI reused the base loader, conditioning and sampler selector, as it did
for Fusion 8. Both Pika sampling steps ran. The shorter sampling loop is the
clearest speed signal. The 16.41 seconds include this run's particular cache
state. There were no loading warnings or out-of-memory errors. The clip
decoded to 124 H.264 frames at 608 × 352 and 24 fps with 5.167 seconds of
32 kHz stereo AAC audio.

I heard both sentences clearly in a light voice close to the reference.
There is a rustle and a short thump before the words. The turn is easy to
read, with a larger sideways sway than the Fusion takes. The bob, glasses,
gold collar and red shoulder pieces remain recognizable. The glasses catch
a pronounced green reflection and the chin and neck texture shifts during
the turn. The biggest departure is a rack of bright costumes filling the
requested uncluttered room. This is a subjective review of one seed.

The native workflow trial is separate from the supported preset list.
Open `compare-six.html` in the same evidence folder to play all six clips
or compare Pika with a single earlier take. Its graph, history, file
identity, memory samples, server log and clip are under `pika-turbo2/`.

## Local evidence

Open `artifacts/h3-3080-20261214/compare.html` in the checkout to play the
five clips together, change which one is audible, step through frames or
listen to the voice reference. Each title opens its original MP4. The
ignored evidence folder also holds `results.json`, `catalog.json`,
`verified-weights.json`, `comfy-runtime.log`, the trial inputs and settings, and a directory per
preset with its workflow, submission ID, history, memory samples, stream
probe and MP4. Media and references are kept outside the project library.
