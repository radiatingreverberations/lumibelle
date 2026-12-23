import { test, expect } from './fixtures.js';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';

const state = async (request, id) => (await request.get(`/fixtures/${id}/cut`)).json();
async function setup(page, request) {
    const { id } = await (await request.get('/fixtures/new')).json();
    const response = await request.post(`/fixtures/${id}/cut-takes`);
    expect(response.ok(), await response.text()).toBeTruthy();
    const shots = await response.json();
    await page.goto(`/projects/${id}/cut`);
    await expect(page.locator('.cut-heading')).toHaveAttribute('data-interactive', 'true');
    await page.locator('.cut-workspace-toolbar').getByRole('button', { name: 'Choose takes…', exact: true }).click();
    const chooser = page.locator('.cut-chooser');
    await chooser.getByLabel(`Take for ${shots.shots[1].title}`, { exact: true }).selectOption(shots.takes[2].id);
    await chooser.getByRole('button', { name: /Apply changes/ }).click();
    await expect(chooser).not.toBeVisible();
    await expect.poll(async () => (await state(request, id)).clips.length).toBe(2);
    await expect(page.locator('.cut-player')).toHaveAttribute('data-frame-ready', 'true');
    return { id, shots, cut: await state(request, id) };
}
async function shown(page, frame, clipId) {
    const player = page.locator('.cut-player');
    await expect(player).toHaveAttribute('data-frame-ready', 'true');
    await expect(player).toHaveAttribute('data-frame-index', String(frame));
    if (clipId) await expect(player).toHaveAttribute('data-clip-id', clipId);
    await expect(player.locator('.cut-paused-frame')).toBeVisible();
}
async function sourceFrame(page, frame) {
    // Range inputs publish on input, without a blur or a server round trip.
    await page.getByRole('slider', { name: 'Source frame', exact: true }).evaluate((input, frame) => {
        input.value = String(frame + 1); input.dispatchEvent(new Event('input', { bubbles: true }));
    }, frame);
}

test('End here trims the visible clip, not stale selection, includes that frame and undoes once', async ({ page, request }) => {
    const { id, cut } = await setup(page, request);
    const last = cut.clips[1];
    await page.getByRole('slider', { name: 'Cut position', exact: true }).focus();
    await page.keyboard.press('End'); await shown(page, last.endFrameExclusive - 1, last.id);
    await expect(page.locator('.timeline-clip.selected')).toHaveAttribute('data-clip-id', cut.clips[0].id);
    await page.getByRole('button', { name: 'Previous frame', exact: true }).click();
    await shown(page, last.endFrameExclusive - 2, last.id);
    await expect(page.locator('[data-trim-target]')).toContainText(last.shotTitle);
    await page.getByRole('button', { name: 'End here', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[1].endFrameExclusive).toBe(last.endFrameExclusive - 1);
    await shown(page, last.endFrameExclusive - 2, last.id);
    await expect(page.locator('.timeline-clip.selected')).toHaveAttribute('data-clip-id', last.id);
    await expect(page.getByRole('button', { name: 'End here', exact: true })).toBeDisabled();
    await page.getByRole('button', { name: 'Undo', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips).toEqual(cut.clips);
    await page.getByRole('button', { name: 'Redo', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[1].endFrameExclusive).toBe(last.endFrameExclusive - 1);
});

test('full-source frame review restores trimmed frames and supports keyboard precision', async ({ page, request }) => {
    const { id, cut } = await setup(page, request);
    cut.clips[0].startFrame = 5; cut.clips[0].endFrameExclusive = 20;
    await request.post(`/fixtures/${id}/cut`, { data: cut.clips }); await page.reload();
    await shown(page, 5, cut.clips[0].id);
    await page.getByRole('button', { name: 'Preview selected clip', exact: true }).click();
    const slider = page.getByRole('slider', { name: 'Source frame', exact: true });
    await slider.focus(); await page.keyboard.press('Home'); await shown(page, 0);
    await expect(page.getByRole('button', { name: 'End here', exact: true })).toBeDisabled();
    await page.getByRole('button', { name: 'Start here', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[0].startFrame).toBe(0);
    await shown(page, 0);
    await page.getByRole('button', { name: 'Next frame', exact: true }).click(); await shown(page, 1);
    await page.getByRole('button', { name: 'Previous frame', exact: true }).click(); await shown(page, 0);
    await slider.focus(); await page.keyboard.press('End'); await shown(page, cut.clips[0].frameCount - 1);
    await page.getByRole('button', { name: 'End here', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[0].endFrameExclusive).toBe(cut.clips[0].frameCount);
    await shown(page, cut.clips[0].frameCount - 1);
    await expect(page.getByRole('button', { name: 'Next frame', exact: true })).toBeDisabled();
    await page.getByRole('button', { name: 'Return to cut', exact: true }).click();
    await expect(slider).not.toBeVisible();
    await page.setViewportSize({ width: 390, height: 844 });
    await page.getByRole('button', { name: 'Preview selected clip', exact: true }).click();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await expect(slider).toBeVisible();
});

test('failed frame review cannot create a trim and retry restores the exact target', async ({ page, request }) => {
    const { id, cut } = await setup(page, request);
    await page.getByRole('button', { name: 'Preview selected clip', exact: true }).click();
    const url = `**/takes/${cut.clips[0].takeId}/frames/10`;
    await page.route(url, route => route.request().resourceType() === 'fetch' ? route.abort() : route.continue());
    await sourceFrame(page, 10);
    await expect(page.getByRole('button', { name: 'Retry frame', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Start here', exact: true })).toBeDisabled();
    await expect(page.getByRole('button', { name: 'End here', exact: true })).toBeDisabled();
    expect((await state(request, id)).clips).toEqual(cut.clips);
    await page.unroute(url);
    await page.getByRole('button', { name: 'Retry frame', exact: true }).click(); await shown(page, 10);
    await page.getByRole('button', { name: 'End here', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[0].endFrameExclusive).toBe(11);
});

test('replacing a take invalidates full-source review before new marks can be made', async ({ page, request }) => {
    const { id, cut, shots } = await setup(page, request);
    await page.getByRole('button', { name: 'Preview selected clip', exact: true }).click();
    await sourceFrame(page, 10); await shown(page, 10);
    await page.getByRole('combobox', { name: 'Take', exact: true }).selectOption(shots.takes[1].id);
    await expect.poll(async () => (await state(request, id)).clips[0].takeId).toBe(shots.takes[1].id);
    await shown(page, 0, cut.clips[0].id);
    await expect(page.locator('.cut-player')).toHaveAttribute('data-frame-take-id', shots.takes[1].id);
    await expect(page.getByRole('slider', { name: 'Source frame', exact: true })).not.toBeVisible();
    await page.getByRole('button', { name: 'Next frame', exact: true }).click(); await shown(page, 1);
    await page.getByRole('button', { name: 'End here', exact: true }).click();
    await expect.poll(async () => (await state(request, id)).clips[0].endFrameExclusive).toBe(2);
});

test('picture inserts use source frames while marks stay on the original soundtrack', async ({page,request}) => {
    const { id, cut } = await setup(page,request);
    const [base, source] = cut.clips;
    const controls = page.locator('.picture-inserts');
    await controls.locator('summary').click();
    await controls.getByLabel('Picture source').selectOption(source.takeId);
    await controls.getByLabel('First').fill('4');
    await controls.getByLabel('Last').fill('9');
    await controls.getByLabel('Place at').fill(String(base.startFrame + 1));
    await controls.getByRole('button', { name: 'Add insert' }).click();
    await expect.poll(async () => (await state(request,id)).clips[0].inserts?.[0]?.takeId).toBe(source.takeId);
    await shown(page,3,base.id);
    await expect(page.locator('.cut-player')).toHaveAttribute('data-frame-take-id',source.takeId);
    await page.getByRole('button',{name:'Next frame',exact:true}).click();
    await shown(page,4,base.id);
    await page.getByRole('button',{name:'Start here',exact:true}).click();
    await expect.poll(async () => (await state(request,id)).clips[0].startFrame).toBe(base.startFrame+1);
    await controls.getByRole('button',{name:'Remove',exact:true}).click();
    await expect.poll(async () => (await state(request,id)).clips[0].inserts?.length).toBe(0);
    await shown(page,base.startFrame+1,base.id);
});

test('adjacent picture inserts hold the soundtrack until the next source is decoded and cued', async ({ page, request }) => {
    const { id, shots, cut } = await setup(page, request);
    const [base, source] = cut.clips;
    const second = shots.takes[1].id;
    base.inserts = [
        { takeId: source.takeId, startFrame: 3, endFrameExclusive: 15, destination: 0 },
        { takeId: second, startFrame: 7, endFrameExclusive: 24, destination: 12 }
    ];
    const saved = await request.post(`/fixtures/${id}/cut`, { data: [base] });
    expect(saved.ok(), await saved.text()).toBeTruthy();
    await page.reload();
    await shown(page, 3, base.id);
    const player = page.locator('.cut-player');
    await player.evaluate((root, fps) => {
        root.pictureStarts = [];
        root.addEventListener('play', ({ target }) => {
            if (!target.matches('.cut-picture')) return;
            root.pictureStarts.push({
                take: target.dataset.takeId, frame: Math.round(target.currentTime * fps),
                ready: !target.hidden && !target.seeking && target.readyState >= 2, muted: target.muted
            });
        }, true);
    }, base.fps);
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    await page.route('**/takes/' + second, async route => { await gate; await route.continue(); });
    try {
        await page.getByRole('button', { name: 'Play from beginning', exact: true }).click();
        const soundtrack = player.locator('video:not(.cut-picture):not([hidden])');
        await expect.poll(() => soundtrack.evaluate((v, fps) => v.paused ? Math.floor(v.currentTime * fps) : -1, base.fps)).toBe(12);
        await expect(player.locator('.cut-buffering')).toBeVisible();
        await expect(player.locator('.cut-picture:not([hidden])')).toHaveAttribute('data-take-id', source.takeId);
        expect(await soundtrack.evaluate(v => v.paused && !v.muted)).toBe(true);
    } finally { release(); }
    await expect(player.getByText('End of cut', { exact: true })).toBeVisible();
    expect(await player.evaluate(root => root.pictureStarts)).toEqual([
        { take: source.takeId, frame: 3, ready: true, muted: true },
        { take: second, frame: 7, ready: true, muted: true }
    ]);
});

for (const stalled of ['picture', 'soundtrack']) test(`a stalled ${stalled} holds both clocks mid-insert until more data arrives`, async ({ page, request }, testInfo) => {
    const { id, cut } = await setup(page, request);
    const [base, source] = cut.clips;
    base.inserts = [{ takeId: source.takeId, startFrame: 0, endFrameExclusive: 43, destination: 0 }];
    const saved = await request.post(`/fixtures/${id}/cut`, { data: [base] });
    expect(saved.ok(), await saved.text()).toBeTruthy();
    await page.reload();
    await shown(page, 0, base.id);
    // Send the MP4 index and roughly a second of video, then withhold the rest.
    const file = testInfo.outputPath('stream.mp4');
    execFileSync('ffmpeg', ['-loglevel', 'error', '-y', '-f', 'lavfi', '-i', 'testsrc2=size=640x384:rate=24:duration=2',
        '-f', 'lavfi', '-i', 'sine=duration=2', '-c:a', 'aac', '-c:v', 'libx264', '-threads', '1',
        '-preset', 'ultrafast', '-crf', '15', '-g', '12', '-movflags', '+faststart', file]);
    const mp4 = readFileSync(file);
    const split = Math.floor(mp4.length / 2);
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    const server = createServer(async (req, response) => {
        const start = Number(req.headers.range?.match(/^bytes=(\d+)-/)?.[1] ?? 0);
        response.writeHead(206, { 'Content-Type': 'video/mp4', 'Content-Length': mp4.length - start,
            'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${mp4.length - 1}/${mp4.length}` });
        if (start < split) response.write(mp4.subarray(start, split));
        await gate;
        response.end(mp4.subarray(Math.max(start, split)));
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    try {
        const url = `http://127.0.0.1:${server.address().port}/insert.mp4`;
        const take = stalled === 'picture' ? source.takeId : base.takeId;
        await page.route('**/takes/' + take, route => route.continue({ url }));
        const player = page.locator('.cut-player');
        const soundtrack = player.locator('video:not(.cut-picture):not([hidden])');
        const picture = player.locator('.cut-picture:not([hidden])');
        await page.getByRole('button', { name: 'Play from beginning', exact: true }).click();
        await expect(picture).toBeVisible();
        await expect.poll(() => soundtrack.evaluate(v => v.currentTime > .4 && v.paused)).toBe(true);
        const held = await soundtrack.evaluate(v => v.currentTime);
        const heldPicture = await picture.evaluate(v => v.currentTime);
        expect(held).toBeLessThan(1.3);
        expect(Math.abs(heldPicture - held)).toBeLessThan(1 / base.fps);
        expect(await picture.evaluate(v => v.paused)).toBe(true);
        await expect(player.locator('.cut-buffering')).toBeVisible();
        await page.waitForTimeout(200);
        expect(await soundtrack.evaluate(v => v.currentTime)).toBeCloseTo(held, 3);
        expect(await picture.evaluate(v => v.currentTime)).toBeCloseTo(heldPicture, 3);
        release();
        await expect.poll(() => player.locator('video:not([hidden])').evaluateAll((both, held) =>
            both.length === 2 && both.every(v => !v.paused && v.currentTime > held + .1), held)).toBe(true);
        await expect(player.getByText('End of cut', { exact: true })).toBeVisible();
    } finally {
        release();
        server.close();
        server.closeAllConnections();
    }
});

test('direct refinements keep clip and insert marks across autosave, reload and return to sources', async ({page,request}) => {
    const {id, cut} = await setup(page, request);
    const [base, source] = cut.clips;
    base.startFrame = 4;
    base.endFrameExclusive = 31;
    base.inserts = [{takeId:source.takeId, startFrame:8, endFrameExclusive:12, destination:4}];
    const initial = await request.post(`/fixtures/${id}/cut`, {data:cut.clips});
    expect(initial.ok()).toBeTruthy();
    await page.reload();
    await shown(page, 8, base.id);
    const refined = [];
    for (const clip of cut.clips) {
        const response = await request.post(`/fixtures/${id}/cut-refinement/${clip.takeId}`);
        expect(response.ok(), await response.text()).toBeTruthy();
        refined.push(await response.json());
    }
    const change = async (sources) => {
        await page.getByRole('button', {name:'Use refinements…'}).click();
        if (sources) await page.getByRole('button', {name:'Source takes',exact:true}).click();
        await page.getByRole('button', {name:'Switch takes (2)'}).click();
        await expect.poll(async () => (await state(request,id)).clips.map(c => c.takeId))
            .toEqual(sources ? [base.takeId, source.takeId] : refined);
        await shown(page,8,base.id);
        await expect(page.locator('.cut-player')).toHaveAttribute('data-frame-take-id',sources ? source.takeId : refined[1]);
    };
    await change(false);
    const updated = (await state(request,id)).clips[0];
    expect([updated.startFrame, updated.endFrameExclusive]).toEqual([4,31]);
    expect(updated.inserts).toEqual([{...base.inserts[0], end:8, takeId:refined[1]}]);
    await page.reload();
    await shown(page,8,base.id);
    await change(true);
    expect((await state(request,id)).clips).toEqual((await initial.json()).clips);
});
