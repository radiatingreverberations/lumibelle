import { test, expect } from './fixtures.js';
import { randomUUID } from 'node:crypto';

async function setup(request) {
  const { id } = await (await request.get('/fixtures/new')).json();
  const response = await request.post(`/fixtures/${id}/review-checks`);
  expect(response.ok(), await response.text()).toBeTruthy();
  return { id, ...(await response.json()) };
}

test('Review opens deterministic findings even from a legacy plan link and links each shot', async ({ page, request }) => {
  const { id, shot } = await setup(request);
  await page.goto(`/projects/${id}/review?planId=00000000-0000-0000-0000-000000000001`);
  await expect(page.getByRole('heading', { name: 'Review', level: 1 })).toBeFocused();
  const checks = page.getByRole('region', { name: 'Continuity checks', exact: true });
  await expect(checks).toContainText('Shots without a selected take');
  await expect(page.getByRole('button', { name: 'Approve plan' })).toHaveCount(0);
  await expect(page.locator('.review-attention-badge')).toHaveCount(0);
  const link = checks.getByRole('link').first();
  await expect(link).toHaveAttribute('href', /shots\?shotId=/);
  await link.click();
  await expect(page).toHaveURL(/shots\?shotId=/);
  await page.goto(`/projects/${id}/review`);
  await page.getByRole('button', { name: 'Run checks again' }).click();
  await expect(page.getByRole('region', { name: 'Continuity checks', exact: true })).toContainText('Shots without a selected take');
});

test('a direct MCP render appears in AI activity while Review stays available', async ({ page, request }) => {
  const { id } = await setup(request);
  await page.goto('/settings/ai?tab=connections&provider=agents');
  await expect(page.locator('h1')).toBeFocused();
  const panel = page.getByRole('tabpanel', { name: 'Agent access' });
  await panel.getByLabel('Allow agent access from this computer').check();
  await panel.getByLabel('Allow editing this library through MCP').check();
  await panel.getByRole('button', { name: 'Show token' }).click();
  await expect(panel.getByLabel('Access token')).toHaveValue(/^[A-Za-z0-9_-]{40,}$/);
  const token = await panel.getByLabel('Access token').inputValue();
  const invoke = async (name, args = {}) => {
    const response = await request.post('/mcp', {
      headers: { Authorization: `Bearer ${token}`, Accept: 'application/json, text/event-stream' },
      data: { jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name, arguments: args } }
    });
    const body = await response.text();
    const rpc = JSON.parse(body.startsWith('event:') ? body.split('\n').find(line => line.startsWith('data:')).slice(5) : body);
    expect(rpc.result?.isError, body).not.toBeTruthy();
    return JSON.parse(rpc.result.content.find(item => item.type === 'text').text);
  };
  await expect.poll(async () => (await request.post('/mcp', {
    headers: { Authorization: `Bearer ${token}`, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 2, method: 'tools/list' }
  })).text()).toContain('generate_takes');
  await invoke('pause_queue', { provider: 'ComfyUI' });
  const shot = await invoke('get_shot', { project: id, shot: '#3' });
  const rendered = await invoke('generate_takes', { project: id, shot: '#3', request_id: randomUUID(), expected_version: shot.setup.version });
  expect(rendered.state).toBe('Waiting');
  await page.goto(`/projects/${id}/review`);
  await expect(page.getByRole('region', { name: 'Continuity checks', exact: true })).toBeVisible();
  await page.locator('.ai-activity-trigger').click();
  const activity = page.getByRole('dialog', { name: 'AI activity', exact: true });
  await expect(activity).toContainText('Not generated');
  await invoke('resume_queue', { provider: 'ComfyUI' });
  await expect.poll(async () => (await invoke('get_request', { project: id, request: rendered.id })).state).toBe('Running');
  await expect(activity).toContainText('Not generated');
  await activity.getByRole('button', { name: 'Close AI activity' }).click();
  await expect(page.getByRole('region', { name: 'Continuity checks', exact: true })).toBeVisible();
});

test('agent access is off until turned on, and the endpoint needs the token', async ({ page, request, baseURL }, testInfo) => {
  const call = token => request.post('/mcp', {
    headers: { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    data: { jsonrpc: '2.0', id: 1, method: 'tools/list' }
  });
  expect((await call('anything')).status()).toBe(404);

  await page.goto('/settings/ai');
  // Focus moves to the heading once the page is interactive.
  await expect(page.locator('h1')).toBeFocused();
  // It belongs to the Connections list only.
  const entry = page.getByRole('tablist', { name: 'Connection providers' }).getByRole('tab', { name: 'Agent access', exact: true });
  await entry.click();
  await expect(entry).toHaveAttribute('aria-selected', 'true');
  const panel = page.getByRole('tabpanel', { name: 'Agent access' });
  await expect(panel).toBeVisible();
  await expect(panel).not.toContainText('Claude');
  const enabled = panel.getByLabel('Allow agent access from this computer');
  await expect(enabled).not.toBeChecked();
  await expect(panel.getByLabel('Access token')).toHaveCount(0);
  await enabled.check();

  await expect(panel.getByLabel('Server address')).toHaveValue(`${baseURL}/mcp`);
  const field = panel.getByLabel('Access token');
  await expect(field).toHaveValue('••••••••');
  await panel.getByRole('button', { name: 'Show token' }).click();
  await expect(field).toHaveValue(/^[A-Za-z0-9_-]{40,}$/);
  const token = await field.inputValue();

  expect((await call(null)).status()).toBe(401);
  const listed = await call(token);
  expect(listed.status()).toBe(200);
  const body = await listed.text();
  expect(body).toContain('run_checks');
  expect(body).not.toContain('edit_shot');
  expect(body).not.toContain('edit_shot');

  const { id } = await setup(request);
  const invoke = (name, args = {}) => request.post('/mcp', {
    headers: { Authorization: `Bearer ${token}`, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name, arguments: args } }
  });
  await invoke('list_projects');
  const mcp = page.getByRole('button', { name: /MCP activity/ });
  const mcpDot = mcp.locator('.mcp-activity-dot');
  await expect(mcpDot).toHaveClass(/recent/);
  await expect(mcp).toHaveAccessibleName(/within the last 30 seconds/);
  await expect(mcpDot).toHaveCSS('background-color', 'rgb(47, 104, 71)');
  await mcp.click();
  const commands = page.getByRole('region', { name: 'MCP commands' });
  await expect(commands).toContainText('list_projects');
  await expect(commands).toContainText('Completed');
  await invoke('get_shot', { project: 'Unknown project', shot: '#1' });
  await expect(commands.locator('li').filter({ hasText: 'get_shot' })).toContainText('Failed');
  await expect(commands).not.toContainText(token);
  await page.screenshot({ path: testInfo.outputPath('mcp-activity.png') });
  await page.keyboard.press('Escape');
  await expect(commands).toHaveCount(0);
  await expect(mcp).toBeFocused();

  // Approval from the agent's conversation is a separate switch, off by default.
  const approval = panel.getByLabel('Allow editing this library through MCP');
  await expect(approval).not.toBeChecked();
  await approval.check();
  await expect(approval).toBeChecked();
  // The checkbox ticks at once; the save lands a moment later.
  await expect.poll(async () => (await call(token)).text()).toContain('edit_shot');

  // Replacing the token refuses the old one.
  await panel.getByRole('button', { name: 'Replace token…' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Replace token', exact: true }).click();
  await expect(field).not.toHaveValue(token);
  expect((await call(token)).status()).toBe(401);

  await enabled.uncheck();
  await expect(field).toHaveCount(0);
  expect((await call(token)).status()).toBe(404);
});
