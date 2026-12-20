// Deterministic transport fixture. Never calls a model, account service or network.
const fs = require('fs');
const path = require('path');
const readline = require('readline');
const childProcess = require('child_process');
const provider = process.argv[2];
fs.writeFileSync(path.join(process.cwd(), provider + '-arguments.json'), JSON.stringify(process.argv.slice(3)));
const worker = childProcess.spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { windowsHide: true, stdio: 'ignore' });
fs.writeFileSync(path.join(process.cwd(), provider + '-child.pid'), String(worker.pid));
const output = message => process.stdout.write(JSON.stringify(message) + '\n');
const notify = (method, params) => output({ method, params });
let turn = 0;
const fixtureModel = { model: 'fixture-model', displayName: 'Fixture', description: 'Test model', isDefault: true, defaultReasoningEffort: 'medium', supportedReasoningEfforts: ['low','medium','high','xhigh','ultra'].map(reasoningEffort => ({reasoningEffort, description: ''})) };
let accountChanged = false, staleReply, repeatCursor = false, requested;
readline.createInterface({ input: process.stdin }).on('line', line => {
  const message = JSON.parse(line);
  if (provider === 'claude') {
    if (message.type === 'control_request') {
      output({ type: 'control_response', response: { subtype: 'success', request_id: message.request_id, response: { account: { email: 'fixture@example.invalid' }, models: [{ value: 'default', displayName: 'Fixture', supportsEffort: true, supportedEffortLevels: ['low', 'medium', 'high', 'max'] }, { value: 'legacy', displayName: 'Legacy' }] } } });
    } else if (message.type === 'control_response' && message.response.request_id === 'model-save') {
      fs.writeFileSync(path.join(process.cwd(), 'claude-save.json'), JSON.stringify(message.response.response));
      output({ type: 'result', subtype: 'success', session_id: 'claude-session' });
    } else if (message.type === 'user') {
      if (JSON.stringify(message.message.content).includes('Save approval fixture')) {
        output({ type: 'control_request', request_id: 'model-save', request: { subtype: 'can_use_tool',
          tool_name: 'mcp__crayon_rhino__run_python', input: { script: 'sc.doc.Save()' } } });
        return;
      }
      fs.writeFileSync(path.join(process.cwd(), 'claude-request.json'), JSON.stringify(message));
      output({ type: 'assistant', message: { id: 'claude-text', content: [{ type: 'text', text: 'Claude fixture reply' }] } });
      output({ type: 'result', subtype: 'success', session_id: 'claude-session' });
    }
    return;
  }
  const reply = result => output({ id: message.id, result });
  switch (message.method) {
    case 'initialize': reply({ userAgent: 'Codex fixture' }); break;
    case 'account/read': reply({ account: { type: 'chatgpt', email: 'fixture@example.invalid', planType: 'plus' } }); break;
    case 'model/list':
      if (repeatCursor) {
        reply({ data: [{ model: 'fixture-incomplete' }], nextCursor: 'loop' });
      } else if (accountChanged && !staleReply) {
        staleReply = reply;
        notify('account/updated', {});
      } else if (accountChanged) {
        staleReply({ data: [{ model: 'fixture-stale' }] });
        reply({ data: [{ model: 'fixture-updated' }, fixtureModel] });
      } else if (!message.params.cursor) {
        reply({ data: [{ model: 'fixture-first' }, { model: 'fixture-hidden', hidden: true }], nextCursor: 'fixture-next' });
      } else if (message.params.cursor === 'fixture-next') {
        reply({ data: [fixtureModel, { model: 'fixture-first' }], nextCursor: null });
      } else throw new Error('Unexpected model cursor');
      break;
    case 'thread/start':
    case 'thread/resume':
      fs.writeFileSync(path.join(process.cwd(), 'thread-request.json'), JSON.stringify(message));
      reply({ thread: { id: 'codex-session' }, model: 'fixture-model' }); break;
    case 'turn/start':
      turn++;
      fs.writeFileSync(path.join(process.cwd(), 'codex-request.json'), JSON.stringify(message));
      if (message.params.sandboxPolicy.type !== 'dangerFullAccess' && !Object.hasOwn(message.params.sandboxPolicy, 'networkAccess')) throw new Error('Sandbox network policy is required');
      reply({ turn: { id: 'turn-' + turn } });
      if (message.params.input[0].text.includes('MCP transport failure')) {
        notify('item/completed', {threadId:'codex-session', item:{type:'mcpToolCall',id:'mcp-'+turn,server:'crayon_rhino',tool:'get_context',arguments:{},status:'failed',error:{message:'Transport send error: connection refused'}}});
        notify('turn/completed', {threadId:'codex-session',turn:{id:'turn-'+turn,status:'completed'}});
        break;
      }
      if (message.params.input[0].text.startsWith('Folder access fixture')) {
        const target = path.resolve('..', 'Game project', 'gltf');
        requested = message.params.input[0].text.endsWith('legacy')
          ? { read: null, write: [target] }
          : { read: null, write: null, entries: [{ access: 'write', path: { type: 'path', path: target } }] };
        output({ id: 'permissions-' + turn, method: 'item/permissions/requestApproval', params: {
          threadId: 'codex-session', turnId: 'turn-' + turn, itemId: 'permission-' + turn, environmentId: null,
          startedAtMs: 1, cwd: process.cwd(), reason: 'Update game assets', permissions: { fileSystem: requested, network: null }
        } });
        break;
      }
      if (message.params.input[0].text.includes('Save approval fixture')) {
        output({ id: 'mcp-approval', method: 'mcpServer/elicitation/request', params: { threadId: 'codex-session',
          serverName: 'crayon_rhino', _meta: { codex_approval_kind: 'mcp_tool_call', tool_name: 'run_command',
            tool_params: { command: '_-SaveAs' } } } });
        break;
      }
      if (message.params.input[0].text.includes('MCP approval fixture')) {
        output({id:'mcp-approval',method:'mcpServer/elicitation/request',params:{threadId:'codex-session',serverName:'crayon_rhino',mode:'form',message:'Allow Rhino to create a box?',requestedSchema:{type:'object',properties:{}},_meta:{codex_approval_kind:'mcp_tool_call',tool_title:'Run Rhino Command',tool_params:{command:'_Box 0,0,0 10,10,0 10'}}}});
        break;
      }
      notify('item/started', { threadId: 'codex-session', item: { type: 'agentMessage', id: 'text-' + turn, text: '' } });
      notify('item/agentMessage/delta', { threadId: 'codex-session', itemId: 'text-' + turn, delta: 'Codex fixture reply' });
      output({ id: 73, method: 'item/commandExecution/requestApproval', params: { threadId: 'codex-session', turnId: 'turn-' + turn, itemId: 'command-' + turn, command: 'fixture-command', reason: 'Test approval' } });
      break;
    case 'turn/interrupt':
      reply({}); notify('turn/completed', { threadId: 'codex-session', turn: { id: 'turn-' + turn, status: 'interrupted' } });
      repeatCursor = true;
      notify('account/updated', {});
      break;
    default:
      if (message.id === 'permissions-' + turn && message.result) {
        fs.writeFileSync('permissions-response.json', JSON.stringify({ requested, result: message.result }));
        notify('turn/completed', { threadId: 'codex-session', turn: { id: 'turn-' + turn, status: 'completed' } });
      }
      if (message.id === 'mcp-approval' && message.result) {
        fs.writeFileSync(path.join(process.cwd(),'mcp-approval-response.json'),JSON.stringify(message));
        const denied = message.result.action === 'decline';
        notify('item/completed',{threadId:'codex-session',item:{type:'mcpToolCall',id:'mcp-'+turn,server:'crayon_rhino',tool:'run_command',arguments:{},status:denied?'failed':'completed',error:denied?{message:'user rejected MCP tool call'}:null,result:denied?null:{content:[{type:'text',text:'Box created'}]}}});
        notify('turn/completed',{threadId:'codex-session',turn:{id:'turn-'+turn,status:'completed'}});
      }
      if (message.id === 73 && message.result) {
        fs.writeFileSync(path.join(process.cwd(), 'approval-response.json'), JSON.stringify(message));
        notify('item/completed', { threadId: 'codex-session', item: { type: 'agentMessage', id: 'text-' + turn, text: 'Codex fixture reply' } });
        notify('turn/completed', { threadId: 'codex-session', turn: { id: 'turn-' + turn, status: 'completed' } });
        accountChanged = true;
        notify('account/updated', {});
      }
  }
});
