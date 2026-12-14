# Install ComfyUI

[ComfyUI](https://github.com/Comfy-Org/ComfyUI) runs Lumibelle's local text generation, reference images, image editing and video takes on your own graphics card. Lumibelle connects to it over HTTP, so it can run on the same computer or another machine you control. You only need it for local generation: writing, asset editing and cutting work without it, and hosted text models are covered in [AI setup](ai-setup.md).

Choose one way to run it:

- [Windows portable](#windows-portable): the official standalone build. Extract and run, no installation.
- [Docker](#docker): a prebuilt image with ComfyUI and its dependencies. Updating means pulling a new image, so an update cannot break an existing installation. Suits Linux, Windows with Docker Desktop, and cloud GPU providers.

Both need a current NVIDIA driver. Either way, you then [add two node packs](#node-packs), download the [text and image models](#text-and-image-models) and [video models](#video-models), and [connect Lumibelle](#connect-lumibelle).

## Windows portable

1. Download [`ComfyUI_windows_portable_nvidia.7z`](https://github.com/Comfy-Org/ComfyUI/releases/latest/download/ComfyUI_windows_portable_nvidia.7z) from the [latest ComfyUI release](https://github.com/Comfy-Org/ComfyUI/releases/latest). It supports NVIDIA 20 series and later; for older cards use `ComfyUI_windows_portable_nvidia_cu126.7z` from the same release.
2. Extract it with [7-Zip](https://7-zip.org), or with File Explorer on a recent Windows version, to a drive with plenty of free space.
3. Run `run_nvidia_gpu.bat` in the extracted `ComfyUI_windows_portable` folder. ComfyUI opens at [http://127.0.0.1:8188](http://127.0.0.1:8188). Keep the console window open while you use Lumibelle.

If ComfyUI does not start, update your NVIDIA driver. A `c10.dll` error means the [Visual C++ Redistributable](https://aka.ms/vc14/vc_redist.x64.exe) is missing.

In this build, models go in `ComfyUI_windows_portable\ComfyUI\models` and node packs in `ComfyUI_windows_portable\ComfyUI\custom_nodes`. To update ComfyUI later, close it and run `update\update_comfyui.bat`.

## Docker

The [comfyui-docker](https://github.com/radiatingreverberations/comfyui-docker) images package ComfyUI with its Python dependencies and are rebuilt when ComfyUI releases. Use `comfyui-extensions`, which adds [ComfyUI-Manager](https://github.com/Comfy-Org/ComfyUI-Manager) and installs the requirements of your node packs each time the container starts.

You need Docker with GPU support: [Docker Desktop](https://docs.docker.com/desktop/) on Windows, or Docker Engine with the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html) on Linux.

Create a folder for ComfyUI, save this as `compose.yaml` in it, and run `docker compose up -d` there:

```yaml
services:
  comfyui:
    image: ghcr.io/radiatingreverberations/comfyui-extensions:latest
    container_name: comfyui
    ports:
      - "127.0.0.1:8188:8188"
    volumes:
      - ./models:/comfyui/models
      - ./custom_nodes:/comfyui/custom_nodes
      - ./user:/comfyui/user
      - ./input:/comfyui/input
      - ./output:/comfyui/output
    deploy:
      resources:
        reservations:
          devices:
            - driver: nvidia
              count: all
              capabilities: [gpu]
    restart: unless-stopped
```

ComfyUI opens at [http://127.0.0.1:8188](http://127.0.0.1:8188). The mounted folders keep your models, node packs and settings when the container is replaced; without them, everything is lost on update. The `127.0.0.1` port binding keeps ComfyUI reachable only from this computer. To run it on another machine, see the image's notes on [SSH tunnels](https://github.com/radiatingreverberations/comfyui-docker/blob/main/SSH.md) rather than exposing the port.

Models go in `models` and node packs in `custom_nodes` beside `compose.yaml`. To update ComfyUI, run `docker compose pull`, then `docker compose up -d`. Update the image rather than updating ComfyUI from inside it.

On Windows, Docker runs in a WSL2 virtual machine, and models load slowly from Windows drives. Keep the ComfyUI folder on the Linux file system, for example under `\\wsl$\Ubuntu\home\<you>`, if loading is slow.

## Node packs

Image editing needs two node packs. Reference images and text generation work without them.

- [comfyui-krea2edit](https://github.com/lbouaraba/comfyui-krea2edit) (**Krea 2 Identity Edit**)
- [comfyui-tooling-nodes](https://github.com/Acly/comfyui-tooling-nodes)

With [Git](https://git-scm.com), run these in the `custom_nodes` folder:

```powershell
git clone https://github.com/lbouaraba/comfyui-krea2edit
git clone https://github.com/Acly/comfyui-tooling-nodes
```

Without Git, choose **Code → Download ZIP** on each GitHub page and extract it so that its folder sits directly inside `custom_nodes`. With the Docker image you can instead search for both in ComfyUI-Manager and install them there.

Neither pack needs extra Python packages. Restart ComfyUI afterwards: close and rerun `run_nvidia_gpu.bat`, or run `docker compose restart`. Update a pack with `git pull` in its folder, or by downloading it again.

## Text and image models

Download these files into the listed folders under `models`. Together they take about 30 GB. Subfolders are allowed. These are the files Lumibelle selects by default; other variants, such as `krea2_turbo_fp8_scaled.safetensors`, can be chosen in **AI settings**.

| File | Folder | Used for |
| --- | --- | --- |
| [`gemma4_e4b_it_fp8_scaled.safetensors`](https://huggingface.co/Comfy-Org/gemma-4/blob/main/text_encoders/gemma4_e4b_it_fp8_scaled.safetensors) | `text_encoders` | Text generation |
| [`krea2_turbo_int8_convrot.safetensors`](https://huggingface.co/Comfy-Org/Krea-2/blob/main/diffusion_models/krea2_turbo_int8_convrot.safetensors) | `diffusion_models` | Reference images and editing |
| [`qwen3vl_4b_fp8_scaled.safetensors`](https://huggingface.co/Comfy-Org/Krea-2/blob/main/text_encoders/qwen3vl_4b_fp8_scaled.safetensors) | `text_encoders` | Reference images and editing |
| [`qwen_image_vae.safetensors`](https://huggingface.co/Comfy-Org/Krea-2/blob/main/vae/qwen_image_vae.safetensors) | `vae` | Reference images and editing |
| [`krea2_identity_edit_v1_2.safetensors`](https://huggingface.co/conradlocke/krea2-identity-edit/blob/main/krea2_identity_edit_v1_2.safetensors) | `loras` | Editing |

Choose the download button on each Hugging Face page. You can start with only the files for the features you want; Lumibelle disables what is missing and leaves the rest working. [FLUX.2 Klein 9B KV](ai-setup.md#flux2-klein-9b-kv) is an alternative image workflow with its own files.

## Video models

Shots generates takes with [MiniMax H3](https://huggingface.co/MiniMaxAI/MiniMax-H3) Ref2VA, which runs on nodes built into current ComfyUI, so no node pack is needed. It needs four files, about 40 GB in total:

| File | Folder | Source |
| --- | --- | --- |
| [`minimax_h3_ref2va_pruned_int8_convrot.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/diffusion_models/minimax_h3_ref2va_pruned_int8_convrot.safetensors) | `diffusion_models` | [Comfy-Org](https://huggingface.co/Comfy-Org/MiniMax-H3) |
| [`qwen3vl_32b_minimax_h3_nvfp4_awq.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/text_encoders/qwen3vl_32b_minimax_h3_nvfp4_awq.safetensors) | `text_encoders` | [Comfy-Org](https://huggingface.co/Comfy-Org/MiniMax-H3) |
| [`minimax_h3_video_vae_int8_convrot.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/vae/minimax_h3_video_vae_int8_convrot.safetensors) | `vae` | [Comfy-Org](https://huggingface.co/Comfy-Org/MiniMax-H3) |
| [`minimax_h3_audio_vae_fp32.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/vae/minimax_h3_audio_vae_fp32.safetensors) | `vae` | [Comfy-Org](https://huggingface.co/Comfy-Org/MiniMax-H3) |

These are the files ComfyUI's own Ref2VA template uses. The model is MiniMax's own Ref2VA weights, as packaged by Comfy-Org, and several acceleration adapters were trained on it. MiniMax released two H3 checkpoints: FL2VA, which starts from a first or last frame, and Ref2VA, the only one that takes reference images. Community models [merge the two](https://huggingface.co/smhfacct/Minimax-H3-fl2va-ref2va-hybrid-models), keeping Ref2VA's reference inputs while taking other weights from FL2VA. Lumibelle hasn't compared these models systematically, so try more than one with your own references. The encoder's NVFP4 format is a 4-bit format meant for NVIDIA RTX 50 series cards. Alternatives are Comfy-Org's 8-bit [`qwen3vl_32b_minimax_h3_int8_convrot.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/text_encoders/qwen3vl_32b_minimax_h3_int8_convrot.safetensors) (about 27 GB) and koongrizzly's [`qwen3vl_32b_minimax_h3-w4a8_convrot.safetensors`](https://huggingface.co/koongrizzly/MiniMax_H3_int4_W4A8_ConvRot_Pruned/blob/main/text_encoders/qwen3vl_32b_minimax_h3-w4a8_convrot.safetensors) (about 16 GB). For the video VAE, Comfy-Org's larger [`minimax_h3_video_vae_fp16.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/vae/minimax_h3_video_vae_fp16.safetensors) (about 5 GB) also works.

Lumibelle also suggests these alternative models. Hovering a model's size on the settings page estimates which common card holds it fully; smaller cards still work, more slowly, because ComfyUI streams the rest from system memory.

- [`minimax_h3_ref2va_pruned_w6a8.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/diffusion_models/minimax_h3_ref2va_pruned_w6a8.safetensors) (about 16 GB), from Comfy-Org: the same official weights in a smaller format.
- [`minimax_h3_ref2va_pruned_w4a8_mixed.safetensors`](https://huggingface.co/Kijai/MiniMax-H3-experimental/blob/main/minimax_h3_ref2va_pruned_w4a8_mixed.safetensors) (about 12 GB): the official weights smaller still, from Kijai's repository of experiments, so it may change or disappear.
- [`Minimax-h3_Singularity_ref2va_Pruned_v1.3_int8.safetensors`](https://huggingface.co/WarmBloodAban/Minimax-h3_Singularity/blob/main/Minimax-h3_Singularity_ref2va_Pruned_v1.3_int8.safetensors) (about 21 GB): Singularity v1.3, a community finetune of such a merge. Its author tuned it for clarity, faces, action scenes and camera control.
- [`Minimax-h3_Singularity_ref2va_v1.3_Pruned_w4a8.safetensors`](https://huggingface.co/WarmBloodAban/Minimax-h3_Singularity/blob/main/Minimax-h3_Singularity_ref2va_v1.3_Pruned_w4a8.safetensors) (about 12 GB), from the same repository: Singularity at about half the size.
- [`minimax_h3_hybrid_fl2va_ref2va_b25-49-int8.safetensors`](https://huggingface.co/smhfacct/Minimax-H3-fl2va-ref2va-hybrid-models/blob/main/minimax_h3_hybrid_fl2va_ref2va_b25-49-int8.safetensors) (21 GB): a plain merge of the official weights, without further training. The same repository has `b20-49` and `b15-49`, which follow references more closely at some cost in quality, and `b30-49`, which leans the other way.

To check your setup, open **AI settings → Video models**. Lumibelle checks ComfyUI when the page opens and shows each file as **Installed**, **Missing** or **Other file**, with the folder it belongs in and where to download it. The files from ComfyUI's template are the defaults. To use another installed file, such as one you renamed, choose it from the list on its row. Lumibelle can't tell from a file name whether it's compatible. Choose **Save video models** when you're done.

### Presets

Each preset in the Shots preset picker lists what it needs beyond the four files above, and shows **Ready** once it's all there. Standard, Beta and Euler beta need nothing more.

| Preset | Needs | Folder |
| --- | --- | --- |
| Turbo · 4 steps | [`minimax_h3_ref2v_turbo_4step_v0.1_comfyui_bf16.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/loras/minimax_h3_ref2v_turbo_4step_v0.1_comfyui_bf16.safetensors), which the Singularity author recommends. Use the `ref2v` file; the `fl2v` LoRAs beside it belong to a different workflow. | `models/loras` |
| Fusion Lite and pDMD base | [`minimax_h3_ref2va_pruned_int8_convrot.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/4b53a35191437de05370da548e59aeabe2a5a09a/diffusion_models/minimax_h3_ref2va_pruned_int8_convrot.safetensors). Reuse the official pruned INT8 Ref2VA file if installed. | `models/diffusion_models` |
| Turbo Fusion Lite · 4 steps | [`minimax_h3_ref2v_turbo_fusion_4step_v1.0_lite_r32_pruned_comfyui.safetensors`](https://huggingface.co/lightx2v/Minimax-H3-Turbo-Fusion/blob/660ce29d8082a504bc14bf6b7299e60441c05633/pruned/minimax_h3_ref2v_turbo_fusion_4step_v1.0_lite_r32_pruned_comfyui.safetensors) | `models/loras` |
| Turbo Fusion Lite · 8 steps | [`minimax_h3_ref2v_turbo_fusion_8step_v1.0_lite_r32_pruned_comfyui.safetensors`](https://huggingface.co/lightx2v/Minimax-H3-Turbo-Fusion/blob/660ce29d8082a504bc14bf6b7299e60441c05633/pruned/minimax_h3_ref2v_turbo_fusion_8step_v1.0_lite_r32_pruned_comfyui.safetensors) | `models/loras` |
| pDMD · 4 steps | [`minimax_h3_pdmd_4nfe_comfyui_v6.safetensors`](https://huggingface.co/Iwannapose/minimax_h3_pdmd_4nfe_comfyui/blob/ae6ab62d28754b9ce052798b92d9567161568f28/minimax_h3_pdmd_4nfe_comfyui_v6.safetensors). The original distillation targeted FL2VA. Check Ref2VA results before committing to a sequence. | `models/loras` |
| ErosMax Orthfix · 8 steps | [`10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_Compact.safetensors`](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned/blob/fc341b1cf713348e3421a32dd1ad369b8332a5d6/10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_Compact.safetensors) (default) or [`10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_HQ.safetensors`](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned/blob/fc341b1cf713348e3421a32dd1ad369b8332a5d6/10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_HQ.safetensors). Both include Turbo and use Comfy Kitchen and SLA 13%. | `models/diffusion_models` |
| Larry · 6 steps | The [ComfyUI-MiniMax-H3-Turbo](https://github.com/Larryvrh/ComfyUI-MiniMax-H3-Turbo/tree/4274783a23afcfdbea3b4876cb79effd6c510785) node pack, tested at 4274783, with its bundled support files | `custom_nodes` |
| | [`minimax_h3_turbo_v4_step600_ema.safetensors`](https://huggingface.co/larryvrh/MiniMax-H3-Turbo-Lora/blob/43a74557ac3f6539db8e0f2a959d03feb7a81480/minimax_h3_turbo_v4_step600_ema.safetensors) | `models/loras` |
| 10Eros Compact · 8 steps | [ErosMax v1 Compact (14.50 GB)](https://huggingface.co/LokkenJP/TenEros_Max_optimized_learned/blob/f0a3a48b628aa1f5ab2e05d95ff0492226ef063e/10Eros_Max_8stepTurbo_v1.0_hybrid_activation_learned_compact_w4w6int8_14.50gb.safetensors). Select this Hybrid checkpoint under **10Eros Compact** for eight LCM/simple steps. | `models/diffusion_models` |
| Pika H3 Flex - 6 steps | Official pruned INT8 base listed above, plus [`pika_h3_flex_ref2va_v1_bf16.safetensors`](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/main/loras/pika_h3_flex_ref2va_v1_bf16.safetensors), as in ComfyUI's Pika H3 Flex Ref2VA template: strength 1, lcm, BasicGuider and the template's six fixed sigmas. Use the `ref2va` file; the `fl2va` LoRA belongs to the text-to-video and first/last-frame templates. Separate base and adapter selections; don't stack a Turbo or Lightning LoRA. | `models/diffusion_models` and `models/loras` |
| FastH3 Omni - 8 steps | [`fasth3_omniref_8step_pruned_int8_convrot.safetensors`](https://huggingface.co/FastVideo/FastH3-Omni-Comfy/blob/82eff2a6eee6c962846879f4bab52610a4df24d3/diffusion_models/fasth3_omniref_8step_pruned_int8_convrot.safetensors). A complete OmniRef checkpoint, Euler/simple, shifts 12/3, native VSA 10% and Comfy Kitchen attention. | `models/diffusion_models` |

After installing a node pack, restart ComfyUI, then choose **Check again** in Video models.

PDD, SMD, PTD + RefAsymOPD, Beta7 Compact, Spectrum, the original LightX2V 8-step, Turbo at strength 0.75 and standalone HyperFlow are retired. Drafts and named setups keep their saved selections. Pick an available preset before generating again. For Beta7, select ErosMax v1 Hybrid Compact in **Video models** or switch to Orthfix. Existing takes and reels stay playable and exportable. Retries that need a retired recipe stop and explain which preset to change.

Use [motion-reference promotion](../h3/motion-reference-promotion.md) for a fresh Standard final from a fast draft. Baked accelerated checkpoints cannot use Standard partial-denoise refinement.

Lumibelle requires no custom nodes of its own. Requests save [generation settings, prepared inputs and submitted graphs](../h3/generation-recipes.md) using native and upstream node packs.

In **Video models**, select the installed subfolder if needed and save.
Keep published filenames. Each Fusion step count and pDMD needs its own
matching adapter. Lumibelle applies it once at strength 1 with Euler/simple.
Keep these files out of character and style selections. See the
[generation recipes](../h3/generation-presets.md) for the sampling details.

### Optional add-ons

**The latent upscaler** is used by **Upscaled preview** in the Shots resolution picker, which samples at a smaller size and upscales the result to full size in the same job, and by [refining a take](shots.md#refine-a-take-at-a-larger-size) at a larger size. It needs one latent upscaler node pack, either [Comfyui_Minimax_h3_latent_Upscaler-Plus](https://github.com/xmarre/Comfyui_Minimax_h3_latent_Upscaler-Plus/tree/db76324d6bbf231bebcb9d794e133ef4d4d9ee87) (tested at db76324) or the original [Comfyui_Minimax_h3_latent_Upscaler](https://github.com/LBH-123-AI/Comfyui_Minimax_h3_latent_Upscaler/tree/d7c01b9011f2e8439493f6c02c29995a27df276f) (tested at d7c01b9). Install only one: they register the same node. It also needs [`minimax_h3_latent_upscaler_3d_conv_v1_fp16.safetensors`](https://huggingface.co/LBH-123-AI/Minimax_h3_latent_Upscaler/blob/main/minimax_h3_latent_upscaler_3d_conv_v1/minimax_h3_latent_upscaler_3d_conv_v1_fp16.safetensors) in `models/latent_upscale_models`.

**SageAttention**, chosen under **Attention**, needs the [ComfyUI-KJNodes](https://github.com/kijai/ComfyUI-KJNodes) node pack and the `sageattention` package in ComfyUI's Python environment. The other attention choices use nodes built into ComfyUI.

### Starting from a frame

A shot that [starts from a take frame](shots.md#continue-from-a-frame) anchors that frame with ComfyUI's built-in `MiniMaxH3AddGuide` node, so it needs no extra files or node packs. If **Generate takes** asks you to update ComfyUI for it, update to a current ComfyUI and refresh video models.

## Connect Lumibelle

With ComfyUI running, open **AI settings → Connections** in Lumibelle, enter `http://127.0.0.1:8188`, check the connection and save.

![The ComfyUI connection after a successful check](https://lumibelle.ai/media/manual/ai-settings-comfyui-connection.png)

Then test a text model and select the image files as described in [AI setup](ai-setup.md#comfyui), and the video files as described [above](#video-models).

Lumibelle never installs nodes or downloads models for you. When a feature reports a missing node or file, add it here and refresh in **AI settings**.
