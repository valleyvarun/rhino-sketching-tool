// Dependency-free smoke tests against the actual embedded pages in headless Chrome.
// node rhino-8-plugin/scripts/verify-ui.mjs
import { spawn } from 'node:child_process';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import assert from 'node:assert/strict';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const output = path.join(root, 'bin', 'UiValidation');
await mkdir(output, { recursive: true });
const chrome = process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const profile = path.join(output, 'chrome-' + process.pid);
const child = spawn(chrome, ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'], { windowsHide: true, stdio: ['ignore','ignore','pipe'] });
let browserErrors = '';
child.stderr.on('data', data => browserErrors += data.toString());
let socket;
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function pageFile(name) {
  try { return await readFile(path.join(root, 'UI', 'Web', name), 'utf8'); }
  catch { return readFile(path.join(root, name), 'utf8'); }
}
try {
  let port;
  for (let i = 0; i < 100; i++) {
    try { port = Number((await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); break; } catch { await sleep(100); }
  }
  assert(port, 'Headless Chrome did not start');
  const targets = await (await fetch('http://localhost:' + port + '/json/list')).json();
  socket = new WebSocket(targets.find(x => x.type === 'page').webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
  let id = 0;
  const pending = new Map(), errors = [];
  socket.onclose = event => { for (const request of pending.values()) request.reject(new Error('Chrome disconnected: ' + event.code + ' ' + event.reason + '\n' + browserErrors)); pending.clear(); };
  socket.onmessage = e => {
    const message = JSON.parse(e.data);
    if (message.method === 'Runtime.exceptionThrown') errors.push(message.params.exceptionDetails.text);
    if (!message.id) return;
    const callback = pending.get(message.id); pending.delete(message.id);
    if (message.error) callback.reject(new Error(message.error.message)); else callback.resolve(message.result);
  };
  const call = (method, params = {}) => new Promise((resolve, reject) => {
    const requestId = ++id;
    const timeout = setTimeout(() => { pending.delete(requestId); reject(new Error('CDP timed out: ' + method)); }, 10000);
    pending.set(requestId, { resolve: value => { clearTimeout(timeout); resolve(value); }, reject: error => { clearTimeout(timeout); reject(error); } });
    socket.send(JSON.stringify({ id: requestId, method, params }));
  });
  const evaluate = async expression => {
    const result = await call('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
    if (result.exceptionDetails) throw new Error(JSON.stringify(result.exceptionDetails));
    return result.result.value;
  };
  await call('Runtime.enable'); await call('Page.enable');
  const load = async (html, api, width = 348, height = 900) => {
    await call('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    await call('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(html) });
    for (let i = 0; i < 100; i++) {
      if (await evaluate('typeof window.' + api + ' === "object"')) return;
      await sleep(30);
    }
    throw new Error(api + ' did not initialize');
  };
  const screenshot = async name => {
    const result = await call('Page.captureScreenshot', { format: 'png' });
    await writeFile(path.join(output, name + '.png'), Buffer.from(result.data, 'base64'));
  };
  const agent = await pageFile('agent.html');
  const take = async () => JSON.parse(decodeURIComponent(await evaluate('crayon.take()') || '[]'));
  await load(agent, 'crayon');
  assert.equal(await evaluate('document.querySelector("#chooser").hidden'), false);
  assert.equal(await evaluate('document.querySelector("#chatForm").hidden'), true);
  await screenshot('provider-choice');
  await evaluate('crayon.state({mcpMessage:"Install RhinoMCP from Package Manager: Rhino-MCP-Platform",mcpMissing:true});');
  assert.equal(await evaluate('document.querySelector("#mcpNote").hidden'), false);
  await screenshot('missing-rhinomcp');
  await evaluate('crayon.take(); document.querySelector("[data-act=mcpInstall]").click()');
  assert.equal((await take())[0].type, 'mcpInstall');
  await evaluate('document.querySelector("[data-act=mcpRetry]").click()');
  assert.equal((await take())[0].type, 'mcpRetry');
  await evaluate('crayon.state({mcpMessage:"",mcpMissing:false});');
  assert.equal(await evaluate('document.querySelector("#mcpNote").hidden'), true);
  await evaluate('crayon.take(); document.querySelector("#chooser [data-provider=codex]").click()');
  assert.equal((await take())[0].value, 'codex');
  // Onboarding: the pick shows at once and is asked for only once, until Rhino has switched.
  assert.equal(await evaluate('document.querySelector("#chooser [data-provider=codex]").getAttribute("aria-pressed")'), 'true');
  assert.equal(await evaluate('document.querySelector("#chooser [data-provider=claude]").disabled'), true);
  await evaluate('document.querySelector("#chooser [data-provider=claude]").click()');
  assert.equal(await evaluate('crayon.take()'), '', 'a second pick while switching is ignored');
  // The assistant picked is not installed, or not signed in: the other one is offered.
  await evaluate('crayon.state({provider:"claude", providerLabel:"Claude Code", providerChosen:true, missing:true, signedIn:false})');
  assert.equal(await evaluate('document.querySelector("#chooser").hidden'), true, 'the chooser goes once an assistant is chosen');
  assert.match(await evaluate('document.querySelector("#account").textContent'), /Claude Code was not found/);
  await evaluate('document.querySelector("#account [data-provider=codex]").click()');
  assert.deepEqual((await take()).map((a) => a.type + ':' + a.value), ['provider:codex']);
  await evaluate('crayon.state({missing:false, signedIn:false})');
  assert.match(await evaluate('document.querySelector("#account").textContent'), /Sign in to Claude/);
  await evaluate('document.querySelector("#account [data-act=signin]").click()');
  assert.equal((await take())[0].type, 'signin');
  await evaluate('crayon.state({providerChosen:false, missing:false, signedIn:undefined})');
  assert.equal(await evaluate('document.querySelector("#chooser").hidden'), false);
  assert.equal(await evaluate('document.querySelector("#chooser [data-provider=claude]").disabled'), false, 'the chooser is usable again when shown again');
  const state = { provider: 'codex', providerChosen: true, providerLabel: 'Codex', status: 'idle', model: 'gpt-5.5', chosen: 'default',
    models: [{ value: 'default', label: 'Default', description: '', resolved: 'gpt-5.5' }, { value: 'gpt-5.5', label: 'GPT-5.5', description: 'Most capable' }],
    modes: [['default', 'Ask before edits'], ['acceptEdits', 'Edit project files', 'Ask for access to other folders.'], ['fullAccess', 'Full access', 'Edit files and run commands with network access across this computer.']],
    mode: 'default', ids: [], entries: [], attachments: [], folder: 'model', folderPath: 'C:/model', signedIn: true, email: 'Signed in with ChatGPT' };
  await evaluate('crayon.state(' + JSON.stringify(state) + ')');
  assert(await evaluate('document.querySelector("#chatText").getBoundingClientRect().height >= 30'), 'composer input collapsed after provider choice');
  assert.equal(await evaluate('document.querySelector("#hello").hidden'), false, 'empty chat shows the welcome');
  assert.equal(await evaluate('document.querySelector("#modelLabel").textContent'), 'GPT-5.5', 'the model button names the model, never the assistant');
  for (const provider of ['claude', 'codex']) {
    await evaluate('crayon.state(' + JSON.stringify({provider, providerLabel: provider === 'codex' ? 'Codex' : 'Claude Code', efforts: [['default','Default'],['low','Low'],['high','High']], effort: 'default', status: 'idle'}) + ')');
    await evaluate('crayon.take(); document.querySelector("#modelBtn").click(); document.querySelector("#modelMenu [data-effort=high]").click()');
    const effortAction = (await take())[0];
    assert.equal(effortAction.type, 'effort');
    assert.equal(effortAction.value, 'high');
    await evaluate('crayon.state({effort:"high"}); document.querySelector("#modelBtn").click()');
    assert.equal(await evaluate('document.querySelector("#modelMenu [data-effort=high]").getAttribute("aria-checked")'), 'true');
    await screenshot(provider + '-effort');
    await evaluate('crayon.state({status:"working"})');
    assert.equal(await evaluate('document.querySelector("#modelMenu [data-effort=high]").disabled'), true);
    assert.equal(await evaluate('document.querySelector("#sendBtn").classList.contains("stop")'), true, 'while working the send button stops');
    await evaluate('crayon.take(); document.querySelector("#sendBtn").click()');
    assert.equal((await take())[0].type, 'stop');
    await evaluate('crayon.state({status:"idle"}); document.dispatchEvent(new PointerEvent("pointerdown", {bubbles:true}))');
  }
  await evaluate('crayon.take(); document.querySelector("#modeBtn").click()');
  assert.match(await evaluate('document.querySelector("#modeMenu [data-mode=fullAccess] small").textContent'), /network access/);
  await sleep(200);
  await screenshot('codex-permissions');
  await evaluate('document.querySelector("#modeMenu [data-mode=fullAccess]").click()');
  assert.deepEqual((await take()).map((a) => a.type + ':' + a.value), ['mode:fullAccess']);
  assert.equal(await evaluate('document.querySelector("#modeLabel").textContent'), 'Full access');
  await evaluate('document.querySelector("#chatUpload").click()');
  assert.equal((await take())[0].type, 'attach');
  state.attachments = [{ id: 'test-file', name: 'An attached drawing reference.png' }];
  await evaluate('crayon.state(' + JSON.stringify(state) + ')');
  assert.equal(await evaluate('document.querySelector("#sendBtn").disabled'), false, 'attachment-only messages should send');
  await screenshot('codex-attachments');
  await evaluate('document.querySelector("[data-remove]").click()');
  assert.equal((await take())[0].type, 'removeAttachment');
  // An attached image shows as a small thumbnail with its own x; other files keep their name.
  const dot = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';
  state.attachments = [{ id: 'test-image', name: 'pasted.png', image: true, thumb: dot }, { id: 'test-notes', name: 'notes.txt', thumb: '' }];
  await evaluate('crayon.state(' + JSON.stringify(state) + ')');
  assert.equal(await evaluate('document.querySelectorAll("#chatFiles .ag-thumb img").length'), 1, 'an attached image shows as a thumbnail');
  assert.equal(await evaluate('document.querySelectorAll("#chatFiles .ag-file").length'), 1, 'a file that is not an image keeps its name');
  assert(await evaluate('document.querySelector("#chatFiles .ag-thumb").getBoundingClientRect().width <= 48'), 'the thumbnail is small');
  await screenshot('codex-image-thumbnail');
  await evaluate('crayon.take(); document.querySelector("#chatFiles .ag-thumb [data-remove]").click()');
  assert.deepEqual((await take()).map((a) => a.type + ':' + a.value), ['removeAttachment:test-image']);
  state.attachments = [];
  await evaluate('crayon.state(' + JSON.stringify(state) + ')');
  // Text handed over by AgentView (Ctrl + V) goes in at the caret, with Windows line ends put right.
  await evaluate('var box = document.querySelector("#chatText"); box.value = "ab"; box.focus(); box.setSelectionRange(1, 1); crayon.paste("X\\r\\nY")');
  assert.equal(await evaluate('document.querySelector("#chatText").value'), 'aX\nYb', 'pasted text goes in at the caret');
  assert.equal(await evaluate('document.querySelector("#sendBtn").disabled'), false, 'pasted text can be sent');
  await evaluate('document.querySelector("#chatText").value = ""; crayon.take()');
  // A picture pasted into the page itself is handed on as its bytes; text beside a picture stays text.
  await evaluate('(async () => { var blob = await (await fetch(' + JSON.stringify(dot) + ')).blob(); var data = new DataTransfer(); data.items.add(new File([blob], "shot.png", { type: "image/png" })); document.querySelector("#chatText").dispatchEvent(new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true })); })()');
  let pastedPicture = [];
  for (let i = 0; i < 40 && !pastedPicture.length; i++) { await sleep(50); pastedPicture = await take(); }
  assert.equal(pastedPicture.length && pastedPicture[0].type, 'pasteImage', 'a pasted picture is handed to the plug-in');
  assert(pastedPicture[0].data.length > 20 && !/[^A-Za-z0-9+/=]/.test(pastedPicture[0].data), 'as base64');
  assert.equal(await evaluate('(async () => { var blob = await (await fetch(' + JSON.stringify(dot) + ')).blob(); var data = new DataTransfer(); data.items.add(new File([blob], "shot.png", { type: "image/png" })); data.setData("text/plain", "words"); var event = new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true }); document.querySelector("#chatText").dispatchEvent(event); return event.defaultPrevented; })()'), false, 'text with a picture beside it is pasted as text');
  await evaluate('document.querySelector("#chatText").value = "Make the roof curve"; document.querySelector("#chatText").dispatchEvent(new KeyboardEvent("keydown", {key:"Enter", bubbles:true}))');
  assert.deepEqual((await take()).map((a) => a.type + ':' + a.text), ['send:Make the roof curve']);
  await evaluate('crayon.sent(true)');
  assert.equal(await evaluate('document.querySelector("#chatText").value'), '', 'a sent message leaves the box');
  await call('Emulation.setDeviceMetricsOverride', { width: 260, height: 680, deviceScaleFactor: 1, mobile: false });
  assert(await evaluate('document.documentElement.scrollWidth <= innerWidth'), 'chat overflows narrow sidebar');
  for (const width of [150, 200, 260]) {
    await call('Emulation.setDeviceMetricsOverride', { width, height: 680, deviceScaleFactor: 1, mobile: false });
    // Let the page handle resize (which closes any open menu) before clicking.
    await evaluate('new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))');
    assert(await evaluate('document.querySelector("#modelLabel").getBoundingClientRect().width >= 24'), 'the model name is readable at ' + width + ' px');
    const menu = width <= 240 ? 'model' : 'mode';
    await evaluate('document.querySelector("#' + menu + 'Btn").click()');
    await sleep(200);
    await screenshot('codex-permissions-' + width);
    assert(await evaluate('Array.from(document.querySelectorAll("#' + menu + 'Menu [data-mode] b")).filter(b => b.offsetWidth && b.scrollWidth <= b.clientWidth).length === 3'),
      'all permission labels are readable at ' + width + ' px');
    await evaluate('document.querySelector("#' + menu + 'Btn").click()');
  }
  await call('Emulation.setDeviceMetricsOverride', { width: 260, height: 680, deviceScaleFactor: 1, mobile: false });
  await evaluate('crayon.state({reset:true, status:"working", thinking:true, ids:[90,91],entries:[{id:90,kind:"user",text:"Make ten boxes",chips:[{kind:"sketch",label:"Group 2"}]},{id:91,kind:"ask",name:"run_command",text:"Create ten boxes in Rhino",status:"pending",request:"mcp-request"}]});');
  assert.equal(await evaluate('document.querySelector(".ag-user .ag-file.sk span").textContent'), 'Group 2', 'a message shows the groups it took along');
  await evaluate('crayon.state({ids:[90,91,92],entries:[{id:92,kind:"user",text:"Like this",chips:[{kind:"file",label:"pasted.png",thumb:' + JSON.stringify(dot) + '},{kind:"file",label:"notes.txt"}]}]});');
  assert.equal(await evaluate('document.querySelectorAll(".ag-user .ag-thumb img").length'), 1, 'a sent image shows as a thumbnail in the message');
  await evaluate('crayon.state({contextViews:2, ids:[90,91,93],entries:[{id:93,kind:"user",text:"From here",chips:[{kind:"view",label:"Front door"}]}]});');
  assert.equal(await evaluate('document.querySelector(".ag-user .ag-file.vw span").textContent'), 'Front door', 'a message shows the saved views it took along');
  assert.equal(await evaluate('document.querySelector("#chatCtx").textContent'), '2 saved views', 'the composer says how many saved views go with the next message');
  await evaluate('crayon.state({contextViews:0, ids:[90,91]});');
  assert.equal(await evaluate('document.querySelector(".ag-ai").classList.contains("thinking")'), true, 'the loop runs while the agent works');
  assert.equal(await evaluate('document.querySelector(".ag-think").textContent'), 'Thinking');
  await screenshot('mcp-approval');
  assert.equal(await evaluate('document.querySelector("[data-answer=allow]").textContent'), 'Allow once');
  await evaluate('crayon.take(); document.querySelector("[data-answer=allow]").click()');
  const approvalAction = (await take())[0];
  assert.equal(approvalAction.type, 'answer');
  assert.equal(approvalAction.request, 'mcp-request');
  assert.equal(approvalAction.decision, 'allow');
  await evaluate('crayon.state({status:"idle", thinking:false, ids:[90,91,92,93],entries:[{id:91,kind:"ask",name:"run_command",text:"Create ten boxes in Rhino",status:"allowed",request:"mcp-request"},{id:92,kind:"tool",name:"get_context",status:"error",result:"Transport send error: connection refused"},{id:93,kind:"notice",text:"The connection to Rhino dropped.",error:true}]});');
  assert.equal(await evaluate('document.querySelector(".ag-ai").classList.contains("settle")'), true, 'the loop draws itself once when the reply is done');
  assert.match(await evaluate('document.querySelector(".ag-step.err").title'), /connection refused/);
  assert.equal(await evaluate('document.querySelectorAll(".ag-note.err").length'), 1);
  await evaluate('crayon.state({status:"waiting",ids:[90,94],entries:[{id:94,kind:"ask",name:"additional access",text:"write C:/game/gltf",status:"pending",request:"file-permissions",forTurn:true}]});');
  assert.equal(await evaluate('document.querySelector("[data-answer=allow]").textContent'), 'Allow for turn');
  await evaluate('crayon.take(); document.querySelector("[data-answer=always]").click()');
  assert.deepEqual((await take()).map(a => [a.type, a.request, a.decision]), [['answer', 'file-permissions', 'always']]);
  await evaluate('crayon.state({status:"idle",ids:[90]})');
  await evaluate('crayon.state({historyOpen:true, current:"b", history:[{id:"b",title:"Make ten boxes",updated:Date.now()},{id:"a",title:"Earlier chat",updated:Date.now()-86400000}]})');
  assert.equal(await evaluate('document.querySelectorAll("#chatHist [data-hist]").length'), 2);
  assert.equal(await evaluate('document.querySelector("#chatThread").hidden'), true, 'History replaces the conversation while open');
  await evaluate('crayon.take(); document.querySelector("#chatHist [data-hist=a]").click()');
  assert.deepEqual((await take()).map((a) => a.type + ':' + a.value), ['open:a']);

  const logo = await readFile(path.join(root, 'Assets', 'Brand', 'crayon-mark.svg'), 'utf8');
  const release = (await readFile(path.join(root, '..', 'release.version.txt'), 'utf8')).trim();
  const version = 'v' + release.replace(/^(\d+\.\d+)\.0$/, '$1');
  const sidebar = (await pageFile('sidebar.html')).replaceAll('{{VERSION}}', version).replace('{{LOGO}}', logo);
  const sketch = { active: true, tab: 'sketch', dark: false, tool: 0, method: 3, erase: 0, color: '#23262C', size: 6, opacity: 80, hardness: 80, pressure: 70, snap: true, sizePressure: true, opacityPressure: true, cursor: [0,0,0], views: ['Perspective sketch', 'Front elevation'], view: 'Perspective sketch' };
  await load(sidebar.replace('{{MODE}}', 'header'), 'crayonSidebar', 348, 92);
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  await screenshot('sidebar-header');
  assert.equal(await evaluate('document.querySelectorAll(".lockup svg").length'), 1);
  assert.equal(await evaluate('document.querySelector(".lockup").getAttribute("aria-label")'), 'Crayon ' + version);
  assert.equal(await evaluate('document.querySelector(".wordmark small").textContent'), version);
  assert(await evaluate('parseFloat(getComputedStyle(document.querySelector(".wordmark small")).fontSize) < parseFloat(getComputedStyle(document.querySelector(".wordmark")).fontSize)'));
  assert.equal(await evaluate('document.querySelectorAll("[role=tab]").length'), 3);
  assert.equal(await evaluate('document.querySelector("#power").getAttribute("aria-checked")'), 'true');
  await evaluate('crayonSidebar.state(' + JSON.stringify({...sketch, dark: true}) + ')');
  assert.equal(await evaluate('document.documentElement.classList.contains("dark")'), true);
  await sleep(350);
  await screenshot('sidebar-header-dark');
  await evaluate('crayonSidebar.state(' + JSON.stringify({...sketch, dark: false}) + ')');
  assert.equal(await evaluate('document.documentElement.classList.contains("dark")'), false);
  // Narrow panels: nothing in the header overlaps, the tabs fall back to icons.
  for (const width of [150, 180, 240, 290, 291, 300, 315, 316, 348, 560]) {
    await call('Emulation.setDeviceMetricsOverride', { width, height: 120, deviceScaleFactor: 1, mobile: false });
    await evaluate('crayonSidebar.state(' + JSON.stringify({...sketch, tab: 'agent', agentReady: true}) + ')');
    assert(await evaluate(`(() => {
      const version = document.querySelector('.wordmark small').getBoundingClientRect();
      const logo = document.querySelector('.lockup').getBoundingClientRect();
      const history = document.querySelector('#chatHistory').getBoundingClientRect();
      return innerWidth <= 290 ? version.width === 0 :
        version.width > 0 && version.right <= logo.right + 1 && logo.right <= history.left;
    })()`), 'version is clipped or overlaps chat controls at ' + width);
    assert(await evaluate('[...document.querySelectorAll("[role=tab]")].every((b) => b.scrollWidth <= b.clientWidth + 1)'), 'tab labels overflow at ' + width);
    assert(await evaluate('document.documentElement.scrollWidth <= innerWidth'), 'header overflows at ' + width);
  }
  await call('Emulation.setDeviceMetricsOverride', { width: 348, height: 92, deviceScaleFactor: 1, mobile: false });
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  // The header asks Rhino for the height it needs, so the tab switcher is never cropped.
  const told = JSON.parse(decodeURIComponent(await evaluate('crayonSidebar.take()') || '[]'));
  const needed = told.filter((a) => a.type === 'height').map((a) => Number(a.value)).pop();
  assert(needed >= await evaluate('Math.ceil(document.querySelector(".mswitch").getBoundingClientRect().bottom)'), 'the header asks for room for the whole tab switcher');
  await evaluate('document.querySelector("#theme").click(); document.querySelector("[data-tab=layers]").click(); document.querySelector("#power").click()');
  assert.deepEqual((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))')).filter((a) => a.type !== 'height').map((a) => a.type + ':' + a.value), ['theme:dark', 'tab:layers', 'power:']);
  await load(sidebar.replace('{{MODE}}', 'body'), 'crayonSidebar');
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  await screenshot('sidebar-sketch');
  assert.equal(await evaluate('document.querySelectorAll("#bars .cy-bar").length'), 3);
  assert.equal(await evaluate('document.querySelector("#bar-size").previousElementSibling.textContent'), 'Size');
  assert.equal(await evaluate('document.querySelector("#bar-size").getAttribute("aria-label")'), 'Size');
  assert.equal(await evaluate('document.querySelector("[data-pressure=sizePressure]").title'), 'Pen pressure for size');
  assert.deepEqual(await evaluate('[...document.querySelectorAll("#sketch [role=checkbox]")].map(b => b.dataset.check)'), ['snap']);
  assert.equal(await evaluate('document.querySelectorAll("#main [role=switch]").length'), 0, 'no switches in the panel body');
  const pressureStates = () => evaluate('[...document.querySelectorAll("#bars button[data-pressure]")].map(b => b.getAttribute("aria-pressed"))');
  const brushValues = () => evaluate('[...document.querySelectorAll("#bars [role=slider]")].map(b => b.getAttribute("aria-valuenow"))');
  const sidebarActions = () => evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take() || "[]"))');
  assert.deepEqual(await pressureStates(), ['true', 'true', 'false']);
  const initialValues = await brushValues();
  await evaluate('document.querySelector("[data-pressure=hardnessPressure]").click()');
  assert.deepEqual(await pressureStates(), ['true', 'true', 'true']);
  await evaluate('document.querySelector("[data-pressure=sizePressure]").click()');
  assert.deepEqual(await pressureStates(), ['false', 'true', 'true']);
  await evaluate('document.querySelector("[data-pressure=opacityPressure]").focus()');
  await call('Input.dispatchKeyEvent', { type: 'keyDown', key: ' ', code: 'Space', windowsVirtualKeyCode: 32 });
  await call('Input.dispatchKeyEvent', { type: 'keyUp', key: ' ', code: 'Space', windowsVirtualKeyCode: 32 });
  assert.deepEqual(await pressureStates(), ['false', 'false', 'true']);
  assert.deepEqual((await sidebarActions()).map(a => a.type), ['hardnessPressure', 'sizePressure', 'opacityPressure']);
  assert.deepEqual(await brushValues(), initialValues, 'toggling pressure preserves all three slider values');
  await evaluate('document.querySelector(".pr[data-preset=marker]").click()');
  assert.deepEqual(await sidebarActions(), [{ type: 'preset', value: 'marker' }]);
  await evaluate('crayonSidebar.state(' + JSON.stringify({ ...sketch, preset: 'marker', size: 12, opacity: 55, hardness: 90, sizePressure: false, opacityPressure: false, hardnessPressure: false }) + ')');
  assert.deepEqual(await pressureStates(), ['false', 'false', 'false'], 'pressure buttons reflect the preset state sent by Rhino');
  await evaluate('document.querySelector("#bar-size").focus()');
  await call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'ArrowRight', code: 'ArrowRight', windowsVirtualKeyCode: 39 });
  await call('Input.dispatchKeyEvent', { type: 'keyUp', key: 'ArrowRight', code: 'ArrowRight', windowsVirtualKeyCode: 39 });
  assert.deepEqual(await sidebarActions(), [{ type: 'brush', value: 'size', number: 13 }]);
  assert.deepEqual(await brushValues(), ['13', '55', '90']);
  for (const width of [260, 300, 348, 640]) {
    await call('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: 1, mobile: false });
    assert(await evaluate('document.documentElement.scrollWidth <= innerWidth && document.querySelector("#sketch").scrollWidth <= document.querySelector("#sketch").clientWidth'), 'sketch overflows at ' + width);
    assert(await evaluate(`[...document.querySelectorAll("#bars [role=slider]")].every(slider => {
      const button = document.querySelector('[data-pressure="' + slider.dataset.key + 'Pressure"]');
      const bar = slider.getBoundingClientRect(), toggle = button.getBoundingClientRect();
      return bar.width > 0 && bar.right <= toggle.left && toggle.top < bar.bottom && toggle.bottom > bar.top;
    })`), 'each pressure button sits to the right of its slider at ' + width);
  }
  sketch.tab = 'layers';
  sketch.documentId = 1;
  sketch.sketches = [{ id:'b', name: 'Sketch 1', group: 1, ownVisible: true, visible: true, color: '#23262C' }];
  sketch.comments = [{ id:'c', number: 1, text: 'Refine this edge', group: 1, ownVisible: true, visible: true }];
  sketch.sketchGroups = [{id:1,name:'Group 1',active:true,visible:true}];
  sketch.commentGroups = [{id:1,name:'Group 1',active:true,visible:true}];
  sketch.newGroup = true; sketch.hideUsed = true;
  await call('Emulation.setDeviceMetricsOverride', { width: 348, height: 900, deviceScaleFactor: 1, mobile: false });
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  await screenshot('sidebar-layers');
  assert.equal(await evaluate('document.querySelectorAll("#layers .lrow.item").length'), 0, 'sketch and comment groups start collapsed');
  await evaluate('document.querySelector("#sketchGroups [data-act=fold]").click()');
  assert.equal(await evaluate('document.querySelectorAll("#sketchGroups .lrow.item").length'), 1);
  assert.equal(await evaluate('document.querySelector("#commentGroups [data-act=fold]").getAttribute("aria-expanded")'), 'false');
  assert.equal(await evaluate('document.body.textContent.includes("Stroke ")'), false, 'sketches are never called strokes');
  assert.equal(await evaluate('document.querySelector("[data-check=newGroup]").getAttribute("aria-checked")'), 'true');
  assert.equal(await evaluate('document.querySelector("[data-check=hideUsed]").getAttribute("aria-checked")'), 'true');
  await evaluate('crayonSidebar.take(); document.querySelector("[data-check=hideUsed]").click()');
  assert.equal((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))'))[0].type, 'hideUsed');
  await evaluate('document.querySelector("[data-act=groupNew][data-value=sketch]").click()');
  assert.equal((await evaluate('JSON.stringify(JSON.parse(decodeURIComponent(crayonSidebar.take()))[0])')), JSON.stringify({ type: 'groupNew', value: 'sketch' }));
  await evaluate('document.querySelector("#sketchGroups .lrow.grp").click()');
  assert.equal((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))'))[0].value, 'sketch:1');
  await evaluate('crayonSidebar.take(); document.querySelector("#sketchGroups [data-act=groupContext]").click()');
  assert.deepEqual((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))')).map((a) => a.type + ':' + a.value), ['groupContext:sketch:1'], 'each group has a paper plane for sending it to the agent');
  assert.equal(await evaluate('document.querySelector("#sketchGroups [data-act=groupContext]").getAttribute("aria-pressed")'), 'false', 'the paper plane goes grey at once');
  const planeColour = (selector) => evaluate('getComputedStyle(document.querySelector(' + JSON.stringify(selector) + ')).color');
  const violet = await evaluate('(() => { const probe = document.createElement("i"); probe.style.color = "var(--accent)"; document.body.appendChild(probe); const colour = getComputedStyle(probe).color; probe.remove(); return colour; })()');
  assert.notEqual(await planeColour('#sketchGroups [data-act=groupContext]'), violet, 'a group that is not sent has a grey paper plane');
  assert.equal(await planeColour('#commentGroups [data-act=groupContext]'), violet, 'a group that is sent has a violet one');
  assert.equal(await evaluate('document.querySelectorAll("#layers .gai svg").length === document.querySelectorAll("#layers .gai").length && document.querySelectorAll("#layers .gai .ck, #layers [role=checkbox].gai").length === 0'), true, 'the paper plane is not a checkbox');
  assert.equal(await evaluate('document.querySelectorAll("#layers .gck, #layers [data-act=groupActive]").length'), 0, 'the group being drawn in has no tick of its own');
  assert.equal(await evaluate('(() => { const style = getComputedStyle(document.querySelector("#sketchGroups .lrow.grp.picked")); return style.boxShadow !== "none" && style.boxShadow.includes("inset"); })()'), true, 'the group being drawn in has an outline');
  assert.equal(await evaluate('getComputedStyle(document.querySelector("#sketchGroups .lrow.grp:not(.picked)") || document.body).boxShadow'), 'none');
  await evaluate('document.querySelector("#sketchGroups [data-act=groupVisible]").click()');
  assert.equal((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))'))[0].type, 'groupVisible');
  await evaluate('document.querySelector("#sketchGroups .lrow.grp [data-act=groupDelete]").click()');
  assert.deepEqual((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))')).map((a) => a.type + ':' + a.value), ['groupDelete:sketch:1'], 'one click on the trash of a group deletes it');
  await evaluate('document.querySelector("#sketchGroups .lrow.item [data-act=delete]").click()');
  assert.equal(await evaluate('crayonSidebar.take()'), '', 'a second click straight after is ignored: the rows are about to move up');
  await evaluate('document.querySelector("#sketchGroups .lrow.item [data-act=visible]").click()');
  assert.equal((await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))'))[0].value, 'b');
  sketch.sketchGroups = [{id:1,name:'Group 1',active:false,visible:true},{id:2,name:'Group 2',active:true,visible:true}];
  sketch.commentGroups = [{id:1,name:'Group 1',active:true,visible:true},{id:2,name:'Group 2',active:false,visible:true}];
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  assert.equal(await evaluate('document.querySelectorAll("#sketchGroups .lrow.grp.picked").length'), 1);
  assert.equal(await evaluate('document.querySelectorAll("#commentGroups .lrow.grp.picked").length'), 1);
  // Saved views: a row each under Views, the viewport's own one marked, and a tick each for the agent.
  assert.equal(await evaluate('document.querySelector("#viewMeta").textContent'), '0 views');
  assert.equal(await evaluate('document.querySelectorAll("#savedViews .lempty").length'), 1, 'with no saved views the section says so');
  sketch.savedViews = [{ key: 'k1', name: 'Front door', context: false, current: true }, { key: 'k2', name: 'Roof <b>x</b>', context: true, current: false }];
  await evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  await screenshot('sidebar-views');
  assert.equal(await evaluate('document.querySelector("#viewMeta").textContent'), '2 views');
  assert.equal(await evaluate('document.querySelectorAll("#savedViews .lrow.vw").length'), 2, 'each saved view has a row');
  assert.equal(await evaluate('document.querySelectorAll("#savedViews b").length'), 0, 'a view is named as text');
  assert.equal(await evaluate('document.querySelector("#savedViews .lrow.vw.picked").dataset.view'), 'k1', 'the view the viewport is in is marked');
  assert.deepEqual(await evaluate('[...document.querySelectorAll("#savedViews [data-act=viewContext]")].map(b => b.getAttribute("aria-pressed"))'), ['false', 'true']);
  assert(await evaluate('document.querySelector("#agentMeta").textContent.includes("1 view")'), 'the agent section counts the ticked views');
  assert(await evaluate('Math.abs(document.querySelector("#savedViews .gai").getBoundingClientRect().left - document.querySelector("#sketchGroups .gai").getBoundingClientRect().left) < 0.5'), 'the views\' paper planes line up with the groups\'');
  const layerActions = async () => (await evaluate('JSON.parse(decodeURIComponent(crayonSidebar.take()))')).map((a) => a.type + ':' + a.value + (a.name ? ':' + a.name : ''));
  await evaluate('crayonSidebar.take(); document.querySelector("#savedViews [data-act=viewContext]").click()');
  assert.deepEqual(await layerActions(), ['viewContext:k1'], 'each saved view has a paper plane for sending it to the agent');
  assert.equal(await evaluate('document.querySelector("#savedViews [data-act=viewContext]").getAttribute("aria-pressed")'), 'true', 'the paper plane turns violet at once');
  await evaluate('document.querySelector("#savedViews .lrow.vw[data-view=k2] .ln").click()');
  assert.deepEqual(await layerActions(), ['viewGo:k2'], 'a click on a saved view looks through it');
  assert.equal(await evaluate('document.querySelector("#savedViews .lrow.vw.picked").dataset.view'), 'k2');
  await evaluate('document.querySelector("#savedViews [data-act=viewGo]").click()');
  assert.deepEqual(await layerActions(), ['viewGo:k1'], 'so does its camera');
  await evaluate('document.querySelector("#layers [data-act=viewNew]").click()');
  assert.deepEqual(await layerActions(), ['viewNew:'], 'the plus saves the current view');
  assert.equal(await evaluate('document.querySelector("#layers [data-fold=views]").getAttribute("aria-expanded")'), 'true', 'and does not fold the section');
  await evaluate('document.querySelector("#savedViews [data-act=viewRenameStart]").click()');
  await evaluate('(() => { const input = document.querySelector("#savedViews input"); input.value = "Entrance"; input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); })()');
  assert.deepEqual(await layerActions(), ['viewRename:k1:Entrance'], 'a saved view is renamed in place');
  await new Promise((resolve) => setTimeout(resolve, 800)); // a delete straight after another is ignored
  await evaluate('document.querySelector("#savedViews [data-act=viewDelete]").click()');
  assert.deepEqual(await layerActions(), ['viewDelete:k1'], 'one click on the trash of a saved view deletes it');
  assert.equal(await evaluate('document.querySelector("#savedViews .lrow.vw").classList.contains("going")'), true);
  const refreshLayers = () => evaluate('crayonSidebar.state(' + JSON.stringify(sketch) + ')');
  const groups = Array.from({ length: 7 }, (_, i) => ({ id: i + 1, name: 'Group ' + (i + 1), visible: true, active: i === 6 }));
  const groupIds = kind => evaluate(`[...document.querySelectorAll("#${kind}Groups [data-group]")].map(row => Number(row.dataset.group.split(":")[1])).sort((a, b) => a - b)`);
  const toggleList = kind => evaluate(`document.querySelector("#${kind}Groups [data-act=showGroups]").click()`);
  sketch.sketchGroups = sketch.commentGroups = groups.slice(0, 5);
  await refreshLayers();
  assert.equal(await evaluate('document.querySelectorAll("#layers [data-act=showGroups]").length'), 0, 'all five fit without a disclosure');
  sketch.sketchGroups = groups.slice(0, 6);
  sketch.commentGroups = groups;
  await refreshLayers();
  assert.deepEqual(await groupIds('sketch'), [2, 3, 4, 5, 6]);
  assert.deepEqual(await groupIds('comment'), [3, 4, 5, 6, 7]);
  assert.equal(await evaluate('document.querySelectorAll("#layers .lrow.item").length'), 0, 'older groups hide their contents too');
  assert.equal(await evaluate('document.querySelector("#sketchGroups [data-act=showGroups]").textContent.trim().toLowerCase()'), 'show all groups');
  await toggleList('sketch');
  assert.deepEqual(await groupIds('sketch'), [1, 2, 3, 4, 5, 6]);
  assert.deepEqual(await groupIds('comment'), [3, 4, 5, 6, 7], 'the comment list remains collapsed');
  assert.equal(await evaluate('document.querySelectorAll("#sketchGroups .lrow.item").length'), 1, 'a group opened by the user stays open through refreshes');
  await toggleList('comment');
  assert.deepEqual(await groupIds('comment'), [1, 2, 3, 4, 5, 6, 7]);
  assert.equal(await evaluate('document.querySelectorAll("#commentGroups .lrow.item").length'), 0, 'showing more groups leaves their contents collapsed');
  await toggleList('sketch');
  assert.deepEqual(await groupIds('sketch'), [2, 3, 4, 5, 6]);
  sketch.documentId = 2;
  await refreshLayers();
  assert.deepEqual(await groupIds('comment'), [3, 4, 5, 6, 7], 'a newly opened file starts with its latest five groups');
  await toggleList('sketch');
  assert.equal(await evaluate('document.querySelectorAll("#sketchGroups .lrow.item").length'), 0, 'group expansion stays with the previous file');
  await toggleList('sketch');
  await screenshot('sidebar-groups');
  for (const [width, scale] of [[150, 1], [150, 2], [200, 1], [260, 1.5], [348, 1], [348, 1.25]]) {
    await call('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: scale, mobile: false });
    assert(await evaluate('document.querySelector("#layers").scrollWidth <= document.querySelector("#layers").clientWidth && document.documentElement.scrollWidth <= innerWidth'), 'groups overflow at ' + width + ' px, scale ' + scale);
  }
  assert.deepEqual(errors, [], 'JavaScript runtime errors');
  console.log('PASS: provider choice, attachments, sidebar states, responsive widths; screenshots in ' + output);
  await call('Browser.close');
} finally {
  socket?.close();
  child.kill();
}
