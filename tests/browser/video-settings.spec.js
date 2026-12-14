import { test, expect } from './fixtures.js';

test('video setup checks on open and keeps chosen community files through save and reload', async ({ page }) => {
  await page.goto('/settings/ai');
  await expect(page.locator('h1')).toBeFocused();
  await page.getByRole('tab', { name: 'Video models', exact: true }).click();
  const panel = page.locator('.video-model-form');
  const model = panel.locator('[data-requirement=model]');
  // The page checks ComfyUI by itself and says where each file goes and where to get it.
  await expect(panel.locator('[data-requirement=encoder] .video-status')).toHaveText('Installed');
  await expect(panel.locator('.video-setup-summary')).toHaveText(/presets ready|Every preset/);
  await expect(panel.locator('[data-requirement=encoder]')).toContainText('models/text_encoders');
  await expect(panel.locator('[data-requirement=encoder] a').first()).toHaveAttribute('href', /Comfy-Org\/MiniMax-H3\/.*qwen3vl_32b_minimax_h3_nvfp4_awq/);
  await expect(panel.locator('.video-preset-settings > .video-preset-setup')).toHaveCount(12); // H3Presets.Offered
  await expect(panel.locator('.video-preset-setup')).toHaveCount(12);
  const fusion = panel.locator('[data-preset=fusion-lite4]');
  const orthfix = panel.locator('[data-preset=erosmax-orthfix]');
  const pdmd = panel.locator('[data-preset=pdmd4]');
  for (const key of ['fusion-lite4', 'fusion-lite8', 'erosmax-orthfix']) {
    await expect(panel.locator(`[data-preset=${key}] > summary .video-status`)).toHaveText('Ready');
  }
  await expect(pdmd.locator('summary .video-status')).toHaveText('Needs file');
  await pdmd.locator(':scope > summary').click();
  await expect(pdmd).toContainText('FL2VA');
  await expect(pdmd.locator('[data-requirement=pdmd4-adapter] a')).toHaveAttribute('href', /Iwannapose\/.*\/blob\/[a-f0-9]{40}\/.*_v6\.safetensors$/);
  await expect(fusion.locator('[data-requirement=fusion-lite4-adapter] a')).toHaveAttribute('href', /lightx2v\/.*\/pruned\/.*4step.*lite_r32_pruned_comfyui/);
  await expect(orthfix.locator('a')).toHaveCount(2);
  // Latents are saved with built-in nodes: no companion node pack is listed.
  await expect(panel.getByText(/companion (node|pack)/i)).toHaveCount(0);
  const attention = panel.getByLabel('H3 dense attention', { exact: true });
  await panel.locator('[data-add-on=attention] > summary').click();
  await expect(panel.getByRole('checkbox', { name: /Sol-Attn/ })).toHaveCount(0);
  await expect(attention).toHaveValue('ServerDefault');
  await attention.selectOption('Sage');
  await expect(panel.locator('[data-requirement=sage-nodes] .video-status')).toHaveText('Not found');
  await panel.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(attention).toHaveValue('ServerDefault');
  const fusionFile = 'h3/minimax_h3_ref2v_turbo_fusion_4step_v1.0_lite_r32_pruned_comfyui.safetensors';
  const hq = 'h3/10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_HQ.safetensors';
  await fusion.locator(':scope > summary').click();
  const fusionSelect = fusion.locator('[data-requirement=fusion-lite4-adapter] select');
  await expect(fusionSelect.locator('option')).toHaveCount(2);
  await fusionSelect.selectOption(fusionFile);
  await orthfix.locator(':scope > summary').click();
  await orthfix.locator('select').selectOption(hq);
  await expect(orthfix.locator('summary .video-status')).toHaveText('Check again');
  await attention.selectOption('Kitchen');
  // A preset's own file can be a renamed copy.
  await panel.locator('[data-preset=turbo4] > summary').click();
  const turbo4 = panel.locator('[data-preset=turbo4] [data-requirement=turbo4-lora]');
  const turboFile = 'custom/renamed-ref2va-turbo.safetensors';
  await panel.getByLabel('Turbo 4-step LoRA file', { exact: true }).selectOption(turboFile);
  await expect(turbo4.locator('.video-status')).toHaveText('Other file');
  const encoder = panel.locator('[data-requirement=encoder]');
  const custom = 'custom/renamed-h3-encoder.safetensors';
  await expect(panel.getByLabel('Encoder file', { exact: true }).locator('optgroup[label="Other installed files"] option', { hasText: custom })).toHaveCount(1);
  await panel.getByLabel('Encoder file', { exact: true }).selectOption(custom);
  await expect(encoder.locator('.video-status')).toHaveText('Other file');
  await panel.getByRole('button', { name: 'Save video models', exact: true }).click();
  await expect(panel.getByText('Video models saved.', { exact: true })).toBeVisible();
  await page.reload();
  await expect(page.locator('h1')).toBeFocused();
  await page.getByRole('tab', { name: 'Video models', exact: true }).click();
  await panel.locator('[data-add-on=attention] > summary').click();
  await expect(attention).toHaveValue('Kitchen');
  await expect(fusionSelect).toHaveValue(fusionFile);
  await expect(orthfix.locator('select')).toHaveValue(hq);
  await expect(orthfix.locator('summary .video-status')).toHaveText('Ready');
  await expect(model.locator('select')).toHaveValue('minimax_h3_ref2va_pruned_int8_convrot.safetensors');
  await expect(panel.getByLabel('Encoder file', { exact: true })).toHaveValue(custom);
  await expect(encoder.locator('.video-status')).toHaveText('Other file');
  await panel.locator('[data-preset=turbo4] > summary').click();
  await expect(panel.getByLabel('Turbo 4-step LoRA file', { exact: true })).toHaveValue(turboFile);
  await expect(turbo4.locator('.video-status')).toHaveText('Other file');
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(encoder.locator('.video-status')).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
  await page.screenshot({ path: 'test-results/video-settings-mobile.png', fullPage: true });
  await page.setViewportSize({ width: 1440, height: 1000 });
  await model.locator('.video-requirement-options > summary').click();
  await expect(panel.locator('[data-requirement=model] .video-requirement-options a')).toHaveCount(7);
  // Alternatives say one is enough, and their facts are badges that explain themselves.
  await expect(model.locator('.video-requirement-options > summary')).toHaveText('Download one of these (7)');
  const defaultBadge = model.locator('.video-badge', { hasText: /^Default/ });
  await expect(defaultBadge).toHaveAttribute('data-hint', "Lumibelle's default choice.");
  await expect(model.locator('.video-badge[data-kind=size]').first()).toHaveText(/21 GB/);
  // The publisher badge names the account the link points at.
  await expect(model.locator('.video-badge[data-kind=source]').first()).toHaveAttribute('data-hint', 'Published by Comfy-Org on Hugging Face.');
  await defaultBadge.focus();
  await page.screenshot({ path: 'test-results/video-settings-desktop.png', fullPage: true });
  // Cancel discards a new draft.
  const modelFile = panel.getByLabel('Model file', { exact: true });
  await modelFile.selectOption('custom/renamed-ref2va.safetensors');
  await expect(model.locator('.video-status')).toHaveText('Other file');
  await panel.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(modelFile).not.toHaveValue('custom/renamed-ref2va.safetensors');
  // Keep the shared mock settings neutral for subsequent browser walkthroughs.
  await attention.selectOption('ServerDefault');
  await panel.getByRole('button', { name: 'Save video models', exact: true }).click();
});
