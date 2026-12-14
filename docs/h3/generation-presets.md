# H3 generation presets and frame storage

Standard remains the default. Current choices are Standard, Beta, Euler beta,
Larry, Turbo 4-step, Turbo Fusion Lite (4 or 8 steps), pDMD v6 (4 steps),
**10Eros Compact**, **ErosMax Orthfix** (Compact or HQ), **Pika H3 Flex 6-step** and **FastH3 Omni 8-step**. Resolution, references,
authored dialogue, voice inputs and optional identity/style LoRAs stay editable.
New requests save [generation settings and owned inputs](generation-recipes.md).
The [RTX 3080 dialogue comparison](acceleration-benchmark-2026-12-14.md)
covers Hybrid, both Fusion step counts, Orthfix Compact and pDMD v6.

## Drafts and fresh finals

Use **Refine from video…** on a saved take, or on several selected takes, to open a separate editable
Standard draft. It defaults to native resolution, one take and a random seed,
using the ordinary H3 model. The independently copied guide is video-only;
authored dialogue and other enabled voice references remain active. The source video guides the motion. The new render may differ from the original. See [promotion](motion-reference-promotion.md) and the
[30 October trial](promotion-feasibility-2026-10-30.md).

## Complete checkpoints and adapters

[Install the matching files](../manual/comfyui.md#presets) under the published
names. Subfolders work. Each new preset has its own file selection, independent
of the ordinary H3 model and the existing 10Eros Compact choice.

**Turbo Fusion Lite** uses the [pruned rank-32 ComfyUI adapter](https://huggingface.co/lightx2v/Minimax-H3-Turbo-Fusion/tree/660ce29d8082a504bc14bf6b7299e60441c05633/pruned)
for exactly four or eight steps. **pDMD** uses the corrected
[v6 ComfyUI conversion](https://huggingface.co/Iwannapose/minimax_h3_pdmd_4nfe_comfyui/tree/ae6ab62d28754b9ce052798b92d9567161568f28)
for four steps. The [original pDMD distillation](https://github.com/ZeamoxWang/pdmd)
targeted FL2VA. Validate Ref2VA reference adherence on your own material.
These three presets use the official pruned INT8 Ref2VA base, one model-only
adapter at strength 1, BasicGuider, shifts 12/3 and Euler/simple. Keep acceleration
adapters out of the optional character and style LoRAs.

**ErosMax Orthfix** uses a complete Ref2VA checkpoint, either Compact (default,
13.99 GB) or HQ (17.92 GB). Both use the [publisher's first pass](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned/tree/fc341b1cf713348e3421a32dd1ad369b8332a5d6)
with eight LCM/simple steps, BasicGuider, shifts 12/3, Comfy Kitchen and SLA
at 13% keep from 20% to 100% of denoising with no dense block exclusions.
Lumibelle generates a single pass at the requested resolution. Selecting
Orthfix does not change the Hybrid checkpoint or its VSA settings.

10Eros Compact uses the complete **ErosMax v1 Hybrid Compact** (14.50 GB)
checkpoint with embedded Turbo. Install the
[published mixed W4/W6/INT8 Compact file](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned)
in `models/diffusion_models`, then refresh **Video models** and select it under
**10Eros Compact**. The selected filename and sampling recipe are captured with
new requests. When checkpoint identity is available, the file must match the
published SHA-256 for that version.

ErosMax v1 uses eight LCM/simple steps from the first pass of the
[publisher's workflows](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned/tree/f0a3a48b628aa1f5ab2e05d95ff0492226ef063e/SampleWorkFlowTwoPassOptimized).
The preset uses shifts 12/3, BasicGuider, Comfy
Kitchen attention and VSA at 10% keep with dense blocks `0,1`, the full denoising
range, minimum 12288 tokens, 256 extra tokens and `exact_kv_and_rows`. It uses
the configured shared encoder and VAEs.

The upstream simple and advanced graphs use a low-resolution first pass and an
optional latent upscale followed by three LCM steps with the linear-quadratic
scheduler at denoise 0.3. Lumibelle's Compact preset runs a single sampling pass
at the chosen generation resolution. The advanced graph also offers reusable
reference modules and its own clip-continuation path.

Pika H3 Flex is Pika's Ref2VA LoRA, distilled from a 50-step generator to six
steps. Lumibelle follows ComfyUI's [Pika H3 Flex Ref2VA template](https://docs.comfy.org/tutorials/video/pika/pika-h3-flex)
(`video_pika_h3_flex_ref2va`): the official pruned INT8 Ref2VA base, selected
separately, the [`pika_h3_flex_ref2va_v1_bf16.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/loras/pika_h3_flex_ref2va_v1_bf16.safetensors)
LoRA at strength 1, the `lcm` sampler, BasicGuider and `ManualSigmas` values
`1.0, 0.972973, 0.923077, 0.8, 0.571429, 0.333333, 0.0`. Like the template it adds
no shift node. ComfyUI's guide says to keep the sigma list unchanged and not to
stack a Turbo or Lightning LoRA. When model identity evidence is available, the base and LoRA must match
their published SHA-256 values. It uses the configured shared encoder and
VAEs; the template uses the NVFP4-AWQ encoder. ComfyUI's guide reports that camera
amplitude is advisory, that "wide shot" alone often renders as a medium shot, and
that fine contact constraints are unreliable. Its license is the MiniMax H3
Community License.

FastH3 Omni selects its own native ComfyUI OmniRef INT8 ConvRot checkpoint. It
uses eight Euler/simple steps, BasicGuider, shifts 12/3 and Comfy Kitchen attention.
VSA keeps 10%, with no dense-block exclusions, start/end 0/1, minimum 12288 tokens,
256 extra tokens and exact conditioning/audio rows. The older T2V/FL2VA FastH3
checkpoint is a different model. [Native ComfyUI release](https://huggingface.co/FastVideo/FastH3-Omni-Comfy).

Preset names and descriptions present model/recipe facts. They do not attach
quality ratings or experimental badges. GPU benchmark history and limits belong
in the dated findings. FastH3 has CPU and contract coverage.

Standard partial-denoise refinement is unavailable for baked accelerated
checkpoints. Use motion-reference promotion for a fresh Standard final.

Turbo 4-step uses the Ref2V v0.1 LoRA, strength 1. Larry uses its dedicated loader
and sampler, strength 1, six simple-schedule steps and `low_vram=false`.
Beta and Euler beta are 20-step scheduler/sampler variants. Optional character/style LoRAs remain ordered
separately. Acceleration adapters cannot be selected as optional style LoRAs.

Find the Larry installation links and files in **Video models**. The
[11 September comparison](acceleration-benchmark-2026-09-11.md) remains dated
evidence from one seed with W4A8 Ref2VA, 141 frames, Upscaled preview and a
20 GiB RTX 4000 Ada. Larry was acceptable in both scenes. PDD distorted dialogue.
Those observations do not establish behavior on other models or scenes.

## Retired presets

PDD, SMD Ref2VA, PTD + RefAsymOPD, Spectrum, the original LightX2V 8-step
(`turbo8`), Turbo at strength 0.75 and standalone HyperFlow are retired.
Saved shots, named setups and reel drafts keep the original selection until you
choose a replacement. A retired option appears disabled only in a draft that
already uses it. New setups default to Standard.

Beta7 Compact is also retired. Select ErosMax v1 Hybrid Compact in **Video models**
or choose Orthfix. A captured Beta7 render cannot be retried as Hybrid.

Existing media remains playable and exportable. New generation and retries
requiring a retired recipe stop with guidance. To generate again, choose a
supported preset and start a new request. Saved recipes and receipts keep their
original data. No model files are deleted.
The [old HyperFlow document](hyperflow.md) is retained solely as historical evidence.

## Queue and storage

New requests freeze prompt bytes, owned prepared inputs, model/adapter filenames
and sampling/attention settings. Retries validate prepared inputs and retain each
attempt's submitted graph and ordinary ComfyUI history. Model contents and runtime
implementations are not audited by the native workflow. When a recipe includes
file identity evidence, validation checks it against the pinned weights.
Existing historical records retain their data.

**Save lossless frames** is per shot and off by default. Enabling it uses Fast
lossless WebP. Disabling it omits encoding, download, and validation of archives;
MP4 dimensions, logical frame count, 24 fps, and audio remain validated. Archive
timing reads **Not requested**. Refinement packages are independent; existing
refinement workflows retain their own archive and capture requirements.

Playback and saving to Assets share `TakeFrameReader`. It reads an expected
lossless archive, or extracts the requested zero-based MP4 frame with FFmpeg.
A missing expected archive remains an error. MP4 extraction decodes to the exact
frame index, returns one PNG, is limited to two concurrent processes and two
minutes per extraction, and deduplicates concurrent readers. The last cancelled
reader cancels extraction. No complete archive or persistent frame cache is built.
Saved Assets retain frame index, timestamp, take identity, and lossless/compressed
source provenance. Compressed sources are labelled in the player and inspector.

## CPU validation

The preset contract fixture records `INPUT_TYPES` and `RETURN_TYPES` from the
pinned packages above; the recipe fixture records inputs from the committed
benchmark workflows. CPU tests cover graph combinations, strict contracts,
LoRA ordering, snapshots, recovery, and continuation. Synthetic H.264 video
tests exact frame extraction, publication, asset provenance, cancellation, and
trash/restore. Browser tests use mocked catalogs and generated fixture media.
GPU benchmark execution remains manual and outside CI.
