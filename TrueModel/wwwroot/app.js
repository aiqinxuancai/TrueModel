'use strict';
const $ = id => document.getElementById(id);
const esc = x => String(x ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
let setupRequired = false;
let token = '', sites = [], results = [], runs = [], banks = [], fingerprintTasks = [], editAction;
let recentModelResults = [];
let worldMaps = []; // Retained for the internal world-map UI.
let craneRides = [], craneLanguage = 'zh', craneEffort = 'medium';
const protocolLabels = {auto:'自动探测', openai:'OpenAI / Codex', anthropic:'Claude Code', gemini:'Gemini'};
const protocolOptions = [
    ['auto', '自动探测（OpenAI / Claude / Gemini）'],
    ['openai', 'OpenAI / Codex（优先 /v1/responses，自动回退 /v1/chat/completions）'],
    ['anthropic', 'Claude / Claude Code（/v1/messages?beta=true）'],
    ['gemini', 'Google Gemini（/v1beta/models/...:generateContent）']
];
function protocolLabel(protocol) { return protocolLabels[protocol || 'auto'] || protocol || '自动探测'; }
function modelProtocolOptions(siteProtocol) {
    return [['inherit', `跟随站点（${protocolLabel(siteProtocol)}）`], ...protocolOptions];
}
function juiceLabel(r) {
    if (r?.juiceValue != null) return String(r.juiceValue);
    return {Unavailable:'未获取', Failed:'错误', Running:'检测中', Interrupted:'已中断', Success:'未获取'}[r?.juiceStatus] || '—';
}
function juiceTooltip(r) {
    const error = r?.juiceError || ({Unavailable:'未获取有效整数；旧记录未保存具体原因，请重新检测', Failed:'检测出错；旧记录未保存具体错误，请重新检测', Interrupted:'检测已中断，未完成 Juice 获取'}[r?.juiceStatus]);
    return `Juice 为模型自报值，仅供参考\n状态：${juiceLabel(r)}\n${r?.juicePrompt ? '本次请求 Prompt：\n' + r.juicePrompt : '未记录 Prompt（旧记录或尚未检测）'}\n回复：${r?.juiceResponse ?? '—'}${error ? '\n错误：' + error : ''}`;
}
const refreshingJuice = new Set();
function juiceCell(m, r) {
    const latest = m.juiceCheckedAt && (!r || new Date(m.juiceCheckedAt).getTime() > new Date(r.startedAt).getTime() + r.latencyMs) ? m : r;
    const supported = /(?:^|[/\s:_-])(?:chat)?gpt(?:$|[-_.\s\d])/i.test(m.name);
    return `<span class="juice-cell"><span class="probe-${esc(latest?.juiceStatus || 'pending')}" tabindex="0" data-tooltip-key="juice-${m.id}" data-tooltip="${esc(juiceTooltip(latest))}">${juiceLabel(latest)}</span>${supported ? `<button class="icon-button juice-refresh" data-juice="${m.id}" title="单独刷新 Juice" aria-label="刷新 ${esc(m.name)} 的 Juice" ${refreshingJuice.has(m.id) ? 'disabled aria-busy="true"' : ''}><i data-lucide="refresh-cw"></i></button>` : ''}</span>`;
}
function probeLabel(status) {
    return {Success:'通过', Unavailable:'未通过', Failed:'错误', Running:'检测中', Interrupted:'已中断'}[status] || '—';
}
function candyAttempt(r, number) {
    const prefix = number === 1 ? 'candy' : `candy${number}`;
    return {status:r?.[prefix + 'Status'], prompt:r?.[prefix + 'Prompt'], response:r?.[prefix + 'Response'],
        error:r?.[prefix + 'Error'], tokens:r?.[prefix + 'ReasoningTokens'], latency:r?.[prefix + 'LatencyMs']};
}
function candyTestLabel(test, number) { return {1:'题目一', 2:'题目二 · 关键词空白扰动', 3:'题目三 · 关键词空格扰动'}[number]; }
function candyTooltip(r) {
    return [1, 2, 3].map(number => {
        const test = candyAttempt(r, number);
        return `第 ${number} 测（${candyTestLabel(test, number)}）：${probeLabel(test.status)}\n用时：${test.latency == null ? '—' : (test.latency / 1000).toFixed(1) + 's'}\nReason Tok：${test.tokens ?? '—'}${test.tokens == null ? '（接口未返回或旧记录未保存）' : ''}\n判定：回复中出现独立的 21 即通过（前后不能是数字）\n题目：${test.prompt || '尚未检测'}\n回复：${test.response ?? '—'}${test.error ? '\n错误：' + test.error : ''}`;
    }).join('\n\n');
}
function candySummary(r) {
    return `<span class="candy-summary">${[1, 2, 3].map(number => {
        const test = candyAttempt(r, number);
        return `<span class="probe-${esc(test.status || 'pending')} candy-attempt-${number}">${test.status ? probeLabel(test.status) : '未测'}${number}(${esc(test.tokens ?? '—')})</span>`;
    }).join(' ')}</span>`;
}
const refreshingCandy = new Set();
function candyIsBusy(m) {
    return refreshingCandy.has(m.id) || ['Queued', 'Running'].includes(m.candyRefreshStatus);
}
function candyCell(m, r) {
    const latest = m.candyCheckedAt && (!r || new Date(m.candyCheckedAt).getTime() > new Date(r.startedAt).getTime() + r.latencyMs) ? m : r;
    const busy = candyIsBusy(m);
    const status = busy && m.candyRefreshStatus !== 'Running' ? 'Queued' : m.candyRefreshStatus;
    const progress = {Queued:'糖果检测排队中', Running:'糖果检测中', Interrupted:'糖果检测已中断，请重新开始'}[status];
    const tooltip = (progress ? progress + '\n以下为上次结果：\n' : '') + candyTooltip(latest);
    const icon = {Queued:'clock', Interrupted:'circle-alert'}[status] || 'refresh-cw';
    const label = busy ? `${m.name} ${progress}` : `刷新 ${m.name} 的糖果`;
    return `<span class="juice-cell">
        <span class="candy-cell-content" tabindex="0" data-tooltip-key="candy-${m.id}" data-tooltip="${esc(tooltip)}">${candySummary(latest)}</span>
        <button type="button" class="icon-button juice-refresh" data-candy="${m.id}" data-candy-status="${esc(status)}"
            title="${progress || '单独刷新糖果'}" aria-label="${esc(label)}" ${busy ? 'disabled' : ''} ${status === 'Running' ? 'aria-busy="true"' : ''}>
            <i data-lucide="${icon}"></i>
        </button>
    </span>`;
}
async function refreshProbe(id, kind) {
    const busy = kind === 'juice' ? refreshingJuice : refreshingCandy;
    const currentModel = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === id);
    if (busy.has(id) || (kind === 'candy' && currentModel && candyIsBusy(currentModel))) return;
    busy.add(id);
    render();
    try {
        const result = await api(`/models/${id}/${kind}`, 'POST', {});
        const model = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === id);
        if (model) Object.assign(model, result);
        return result;
    } finally { busy.delete(id); render(); }
}
document.addEventListener('click', async event => {
    const button = event.target.closest('button[data-candy]');
    if (!button) return;
    try { const result = await refreshProbe(Number(button.dataset.candy), 'candy'); if (result) message('糖果检测已加入后台队列，刷新或关闭页面不会中断检测'); }
    catch (error) { message(error.message); refresh().catch(() => {}); }
});
async function refreshAllProbes(kind, button, group = 'all') {
    if (button.disabled) return;
    if (kind === 'candy' && group === 'all') {
        button.disabled = true;
        try {
            const result = await api('/candy/refresh-all', 'POST', {});
            message(`已将 ${result.queued} 个模型加入糖果后台检测队列`);
            await refresh();
        } catch (error) { message(error.message); }
        finally { button.disabled = false; render(); }
        return;
    }
    const models = sites.flatMap(s => s.keys.flatMap(k => k.models)).filter(m => kind !== 'juice' || /(?:^|[/\s:_-])(?:chat)?gpt(?:$|[-_.\s\d])/i.test(m.name));
    const busy = kind === 'juice' ? refreshingJuice : refreshingCandy;
    const pending = models.filter(m => (group === 'all' || (group === 'favorite' ? m.isFavorite : detectedToday(m.id))) && !busy.has(m.id) && (kind !== 'candy' || !candyIsBusy(m)));
    button.disabled = true;
    button.setAttribute('aria-busy', 'true');
    let errors = 0, completed = 0;
    try {
        // Limit concurrency so a bulk refresh does not flood upstream services.
        await Promise.all(Array.from({length: Math.min(2, pending.length)}, async () => {
            while (pending.length) {
                const model = pending.shift();
                try { const result = await refreshProbe(model.id, kind); if (result) { completed++; if (result[kind + 'Status'] === 'Failed') errors++; } }
                catch { errors++; }
            }
        }));
        message(kind === 'candy' ? `已将 ${completed} 个模型加入糖果后台检测队列，错误 ${errors} 个` : `Juice 刷新完成：已更新 ${completed} 个，错误 ${errors} 个`);
    } finally { button.disabled = false; button.removeAttribute('aria-busy'); }
}
$('refreshAllJuice').onclick = event => refreshAllProbes('juice', event.currentTarget);
$('refreshAllCandy').onclick = event => refreshAllProbes('candy', event.currentTarget);
document.querySelectorAll('[data-refresh-group]').forEach(button => {
    button.onclick = () => refreshAllProbes(button.dataset.probe, button, button.dataset.refreshGroup);
});
const juicePicker = document.createElement('dialog');
juicePicker.id = 'juicePromptPicker';
juicePicker.setAttribute('aria-labelledby', 'juicePickerTitle');
juicePicker.innerHTML = `
<form id="juicePickerForm">
    <div class="heading">
        <div><h2 id="juicePickerTitle">获取 Juice</h2><p id="juicePickerModel"></p></div>
        <button type="button" id="juicePickerClose" class="icon-button ghost" aria-label="关闭" title="关闭"><i data-lucide="x"></i></button>
    </div>
    <div class="juice-picker-body">
        <div class="juice-picker-field"><label for="juiceMethod">检测方法</label><select id="juiceMethod" aria-describedby="juicePickerHint"></select><p id="juicePickerHint"></p></div>
        <div class="juice-picker-preview"><div id="juicePreviewLabel">检测策略</div><pre id="juicePromptPreview" aria-labelledby="juicePreviewLabel"></pre></div>
    </div>
    <div class="dialog-footer"><button type="button" id="juicePickerCancel">取消</button><button type="submit" class="primary">获取 Juice</button></div>
</form>`;
document.body.append(juicePicker);
let juicePickerModelId, juiceMethods = [], juiceEffort = 'default';
const juiceMethodNames = {xml:'XML 算式', direct:'英文直问', 'direct-instant':'英文立即回答', 'direct-only':'英文仅数字', 'direct-spaced':'英文分隔拼写', arithmetic:'普通算式', chinese:'中文 Juice 询问', 'chinese-direct':'中文果汁直问', 'chinese-only':'中文仅数字'};
$('juicePickerCancel').onclick = $('juicePickerClose').onclick = () => juicePicker.close();
$('juiceMethod').onchange = () => {
    const method = juiceMethods.find(m => m.id === $('juiceMethod').value);
    $('juicePreviewLabel').textContent = method ? '请求文案 · Prompt' : '检测策略';
    $('juicePromptPreview').textContent = method?.prompt || '按历史正常率优先选择文案，遇到拒答或无效回复自动切换。';
    $('juicePickerHint').textContent = (method ? '仅使用所选文案请求一次，结果计入该文案的正常率。' : '取得有效整数即停止。') + `思考等级：${juiceEffort === 'default' ? '接口默认' : juiceEffort}（可在设置中修改）。`;
};
document.addEventListener('click', async event => {
    const button = event.target.closest('button[data-juice]');
    if (!button) return;
    const id = Number(button.dataset.juice);
    if (refreshingJuice.has(id)) return;
    try {
        if (!juiceMethods.length) juiceMethods = await api('/juice-methods');
        juicePickerModelId = id;
        const model = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === id);
        $('juicePickerModel').textContent = model?.name || '';
        $('juiceMethod').innerHTML = '<option value="">自动择优（拒答时自动切换）</option>' + juiceMethods.map(m => `<option value="${esc(m.id)}">${esc(juiceMethodNames[m.id] || m.id)}</option>`).join('');
        $('juiceMethod').onchange();
        if (!juicePicker.open) juicePicker.showModal();
        window.lucide?.createIcons();
    } catch (error) { message(error.message); }
});
$('juicePickerForm').onsubmit = async event => {
    event.preventDefault();
    const id = juicePickerModelId;
    if (refreshingJuice.has(id)) return;
    const methodId = $('juiceMethod').value;
    juicePicker.close();
    refreshingJuice.add(id);
    render();
    try {
        const result = await api(`/models/${id}/juice${methodId ? '?methodId=' + encodeURIComponent(methodId) : ''}`, 'POST', {});
        message('Juice：' + juiceLabel(result));
        await refresh();
    } catch (error) { message(error.message); }
    finally { refreshingJuice.delete(id); render(); }
};
function recentResultsForModel(modelId) {
    const model = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === modelId);
    return recentModelResults.filter(r => r.modelId === modelId && r.modelName === model?.name).slice(0, 10);
}
function detectionMetric(c) { return c?.Similarity != null ? '匹配度' : '概率'; }
function detectionScore(c) { return c?.Similarity ?? c?.Probability ?? 0; }
function attributionReport(r) {
    try { return JSON.parse(r?.attributionJson || 'null'); } catch { return null; }
}
// ModelTrace v6 is open-set: a rejected result means the sample matched no library model confidently.
function attributionRejected(report) { return report?.Decision === 'reject'; }
function attributionSummary(report) {
    const winner = report?.Candidates?.[0];
    if (!winner) return '';
    if (attributionRejected(report)) return `拒绝归因 · 库外概率 ${((report.UnknownProbability || 0) * 100).toFixed(1)}% · 最接近 ${winner.DisplayName || winner.Model} ${(detectionScore(winner) * 100).toFixed(1)}%`;
    return `${winner.DisplayName || winner.Model} · ${detectionMetric(winner)} ${(detectionScore(winner) * 100).toFixed(1)}%`;
}
function attributionResultType(r) {
    const report = attributionReport(r);
    const winner = report?.Candidates?.[0];
    const normalize = value => String(value || '').trim().toLowerCase();
    return r.status !== 'Success' ? 'failure' : !winner ? 'unknown' : attributionRejected(report) ? 'rejected' : normalize(winner.Model || winner.DisplayName) === normalize(r.modelName) ? 'success' : 'mismatch';
}
function latestDetectionTime(modelId) {
    return Date.parse(recentResultsForModel(modelId)[0]?.startedAt) || 0;
}
// "Recent" means the latest detection started today in the browser's local time zone.
function detectedToday(modelId) {
    const latest = latestDetectionTime(modelId);
    if (!latest) return false;
    const date = new Date(latest), now = new Date();
    return date.getFullYear() === now.getFullYear() && date.getMonth() === now.getMonth() && date.getDate() === now.getDate();
}
function recentModelHistory(modelId) {
    const recent = recentResultsForModel(modelId);
    if (!recent.length) return '<span class="muted">暂无检测</span>';
    const dots = recent.map(r => {
        const report = attributionReport(r);
        const type = attributionResultType(r);
        const meaning = {success:'归因一致',mismatch:'归因不符',rejected:'拒绝归因（库外或置信度不足）',failure:'检测失败',unknown:'暂无归因结果'}[type];
        const summary = attributionSummary(report);
        const info = `${r.modelName} · ${meaning}（${statuses[r.status] || r.status}）\n${time(r.startedAt)} · 批次 #${r.runId} · ${(r.latencyMs / 1000).toFixed(1)}s${summary ? `\n归因：${summary}` : ''}\n${juiceTooltip(r)}\n${candyTooltip(r)}${type === 'failure' ? `\n${failureReason(r)}` : ''}`;
        return `<span class="recent-dot ${type}" tabindex="0" data-tooltip-key="result-${r.id}" data-tooltip="${esc(info)}" aria-label="${esc(info)}"></span>`;
    }).join('');
    return `<div class="recent-dots" aria-label="最近十次检测，从左到右由新到旧">${dots}</div><small class="recent-model-time" title="${esc(time(recent[0].startedAt))}">${relativeTime(recent[0].startedAt)}</small>`;
}
const statuses = {Success:'成功',Failed:'失败',Timeout:'超时',Running:'运行中',Queued:'排队中',Completed:'已完成',Cancelled:'已取消',Interrupted:'已中断',Pending:'待检测'};
const badge = s => `<span class="badge ${esc(s)}">${esc(statuses[s] || s)}</span>`;
const time = v => v ? new Date(v).toLocaleString('zh-CN') : '—';
function relativeTime(value) {
    if (!value) return time(value);
    const seconds = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 1000));
    if (seconds < 60) return `${seconds}秒前`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)}分钟前`;
    if (seconds < 86400) return `${Math.floor(seconds / 3600)}小时前`;
    return time(value);
}
function failureReason(result) {
    const reasons = [];
    try { const responses = JSON.parse(result.responsesJson || '[]'); if (Array.isArray(responses)) for (const response of responses) if (typeof response?.Error === 'string' && response.Error.trim()) reasons.push(response.Error); } catch {}
    if (result.error) reasons.push(({Timeout:'请求超时',Cancelled:'检测已取消',Interrupted:'检测因服务中断而停止'})[result.error] || result.error);
    return [...new Set(reasons)].join('\n') || ({Timeout:'请求超时',Cancelled:'检测已取消',Interrupted:'检测因服务中断而停止'})[result.status] || (result.statusCode >= 400 ? `接口返回 HTTP ${result.statusCode}` : '未记录具体失败原因');
}
function reasonContent(reason, id) {
    return `<details class="failure-reason" data-reason-id="${esc(id)}"><summary>${esc(reason.split('\n')[0])}</summary><pre>${esc(reason)}</pre></details>`;
}
function runTargets(run) {
    const targets = run.targets || [];
    if (!targets.length) return '<p class="run-target-empty">未记录检测对象</p>';
    const rows = items => items.map(t => `<div class="run-target"><span class="run-target-model">${esc(t.modelName)}</span><span class="run-target-location">${esc(t.siteName)} <span>/</span> ${esc(t.keyName)}</span></div>`).join('');
    return `<div class="run-targets"><div class="run-target-heading">检测对象 <span>${targets.length} 个模型 · ${new Set(targets.map(t => t.siteName)).size} 个站点</span></div>${rows(targets.slice(0,3))}${targets.length>3?`<details class="run-target-more" data-reason-id="targets-${run.id}"><summary>查看其余 ${targets.length-3} 个模型</summary>${rows(targets.slice(3))}</details>`:''}</div>`;
}
function attributionLabel(r, modelName) {
    const report = attributionReport(r);
    const winner = report?.Candidates?.[0];
    if (!winner) return '—';
    if (attributionRejected(report)) {
        const custom = report.CustomMatch?.Candidates?.find(c => c.Custom);
        const label = `拒绝归因 · 库外 ${((report.UnknownProbability || 0) * 100).toFixed(1)}%`;
        const title = `${report.RejectReason || '未达显著优势阈值'}\n最接近：${winner.DisplayName || winner.Model} ${(detectionScore(winner) * 100).toFixed(1)}%${custom ? `\n自定义库最高：${custom.DisplayName || custom.Model} ${(custom.Probability * 100).toFixed(1)}%` : ''}`;
        return `<span class="attribution-rejected" title="${esc(title)}" aria-label="${esc(label + '；' + title)}">${esc(label)}</span>`;
    }
    const normalize = value => String(value || '').trim().toLowerCase();
    const mismatch = normalize(winner.Model || winner.DisplayName) !== normalize(modelName);
    const label = esc(winner.DisplayName || winner.Model || '—') + ` · ${(detectionScore(winner) * 100).toFixed(1)}%`;
    return mismatch ? `<span class="attribution-mismatch" title="归因候选与配置模型不一致；匹配度或归因概率不代表身份已验证" aria-label="${label}，与配置模型不一致">${label}</span>` : `<span class="attribution-match" title="归因候选与配置模型一致；匹配度或归因概率不代表身份已验证" aria-label="${label}，与配置模型一致">${label}</span>`;
}
function modelStatus(modelId, latestResult) {
    let queued = false;
    for (const run of runs) {
        if (!['Running', 'Queued'].includes(run.status) || !run.targets?.some(t => t.modelId === modelId)) continue;
        if (run.completedModelIds?.includes(modelId) || results.some(r => r.runId === run.id && r.modelId === modelId)) continue;
        if (run.activeModelIds?.includes(modelId)) return 'Running';
        queued = true;
    }
    return queued ? 'Queued' : latestResult?.status || 'Pending';
}
function message(text){$('message').textContent=text;setTimeout(()=>{$('message').textContent='';},7000);}
async function api(path,method='GET',body){const response=await fetch('/api'+path,{method,headers:{'Content-Type':'application/json','X-CSRF-TOKEN':token},body:body===undefined?undefined:JSON.stringify(body)});if(!response.ok){if(response.status===401)showLogin();const error=await response.json().catch(()=>({}));throw Error(error.error||`请求失败 (${response.status})`);}return response.status===204?null:response.json();}
function showLogin(){ $('login').hidden=false;$('application').hidden=true;$('logout').hidden=true;$('sidebar').hidden=true; }
async function session(){const data=await api('/session');token=data.token;setupRequired=(await api('/setup')).required;$('login').querySelector('h1').textContent=setupRequired?'首次启动：创建管理员':'管理员登录';if(data.authenticated){$('login').hidden=true;$('application').hidden=false;$('logout').hidden=false;$('sidebar').hidden=false;await refresh();}else showLogin();}
$('loginForm').onsubmit=async e=>{e.preventDefault();try{const credentials=Object.fromEntries(new FormData(e.target));if(setupRequired)await api('/setup','POST',credentials);await api('/login','POST',credentials);await session();}catch(e){message(e.message);}};
$('logout').onclick=async()=>{await api('/logout','POST',{});await session();};
async function refresh(){[sites,results,runs,banks,recentModelResults,craneRides,fingerprintTasks]=await Promise.all(['/sites','/results','/runs','/banks','/results?perModel=true','/crane-rides/latest','/fingerprint-tasks'].map(p=>api(p)));render();await refreshHlwyBaselines();const settings=await api('/settings');juiceEffort=settings.juiceReasoningEffort;craneLanguage=settings.craneRidingLanguage||'zh';craneEffort=settings.craneRidingReasoningEffort||'medium';if(!document.querySelector('#settingsForm:focus-within'))for(const name of ['attributionLanguage','candyLanguage','candy2Language','candy3Language','craneRidingLanguage','craneRidingReasoningEffort','challengeCount','challengeConcurrency','intervalMinutes','maxConcurrency','timeoutSeconds','candyReasoningEffort','juiceReasoningEffort','detectionMethod','hlwySampleCount','hlwyConcurrency','hlwyAntiTarget']){const field=$('settingsForm').elements[name];if(field.type==='checkbox')field.checked=settings[name];else field.value=name==='timeoutSeconds'?240:settings[name];}updateDetectionSettings();$('nextRun').textContent=`${settings.detectionMethod==='hlwy'?`HLWY · ${settings.hlwySampleCount} 次采样 · ${settings.hlwyConcurrency} 路并发 · 反针对${settings.hlwyAntiTarget?'开启':'关闭'}`:`ModelTrace v6 · ${settings.challengeCount} 个挑战 · ${settings.challengeConcurrency} 路并发`} · 下次定时检测：${time(settings.nextRunAt)}`;}
const updatingFavorites = new Set();
let modelTimeSort = null;
function sortModelRows(models) {
    if (!modelTimeSort) return models;
    const timestamps = new Map(models.map(({m}) => [m.id, Date.parse(recentResultsForModel(m.id)[0]?.startedAt)]));
    return [...models].sort((a, b) => {
        const first = timestamps.get(a.m.id), second = timestamps.get(b.m.id);
        // Keep undetected models last in either direction, and preserve ties.
        if (!Number.isFinite(first)) return Number.isFinite(second) ? 1 : 0;
        if (!Number.isFinite(second)) return -1;
        return modelTimeSort === 'ascending' ? first - second : second - first;
    });
}
function updateModelSortHeaders() {
    $('modelRecentHeader').setAttribute('aria-sort', modelTimeSort || 'none');
    $('modelSiteHeader').setAttribute('aria-sort', modelTimeSort ? 'none' : 'other');
    $('sortModelRecent').textContent = `最近检测 ${modelTimeSort === 'ascending' ? '↑' : modelTimeSort === 'descending' ? '↓' : '↕'}`;
    $('sortModelRecent').title = modelTimeSort === 'descending' ? '点击按检测时间从旧到新排序' : '点击按检测时间从新到旧排序';
}
$('sortModelRecent').onclick = () => {
    modelTimeSort = modelTimeSort === 'descending' ? 'ascending' : 'descending';
    updateModelSortHeaders();
    render();
};
$('sortModelSite').onclick = () => {
    modelTimeSort = null;
    updateModelSortHeaders();
    render();
};
function favoriteButton(m) {
    const label = m.isFavorite ? '取消收藏' : '收藏';
    return `<button class="icon-button favorite-button ${m.isFavorite ? 'is-favorite' : ''}" data-favorite="${m.id}" aria-pressed="${Boolean(m.isFavorite)}" aria-label="${label}模型 ${esc(m.name)}" title="${label}" ${updatingFavorites.has(m.id) ? 'disabled' : ''}><i data-lucide="star" aria-hidden="true"></i></button>`;
}
document.addEventListener('click', async event => {
    const button = event.target.closest('button[data-favorite]');
    if (!button || button.disabled) return;
    const id = Number(button.dataset.favorite);
    const model = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === id);
    if (!model || updatingFavorites.has(id)) return;
    const isFavorite = !model.isFavorite;
    updatingFavorites.add(id);
    render();
    try {
        await api(`/models/${id}/favorite`, 'PUT', { isFavorite });
        await refresh();
        const current = sites.flatMap(s => s.keys.flatMap(k => k.models)).find(m => m.id === id);
        if (current) current.isFavorite = isFavorite;
        message(isFavorite ? '模型已收藏' : '已取消收藏');
    } catch (error) { message(error.message); }
    finally { updatingFavorites.delete(id); render(); }
});
const modelRow = ({s,k,m,r})=>`<tr><td>${esc(s.name)}</td><td>${esc(k.name)}</td><td>${esc(m.name)}</td><td>${badge(modelStatus(m.id,r))}</td><td>${r?(r.latencyMs/1000).toFixed(1)+'s':'—'}</td><td>${attributionLabel(r,m.name)}</td><td>${juiceCell(m,r)}</td><td>${candyCell(m,r)}</td><td>${craneRidingCell(m)}</td><td class="recent-model-cell">${recentModelHistory(m.id)}</td><td><div class="model-actions"><button data-detect-model="${m.id}">检测</button>${r?`<button data-detail="${r.id}">详情</button>`:''}${favoriteButton(m)}</div></td></tr>`;
function render(){const models=sites.flatMap(s=>s.keys.flatMap(k=>k.models.map(m=>({s,k,m,r:recentModelResults.find(r=>r.modelId===m.id&&r.modelName===m.name)||results.find(r=>r.modelId===m.id&&r.modelName===m.name)}))));const latest=models.filter(x=>x.r);$('stats').innerHTML=[['站点',sites.length,'globe','blue'],['Key',sites.reduce((n,s)=>n+s.keys.length,0),'key-round','violet'],['模型',models.length,'box','teal'],['最近成功',latest.filter(x=>x.r.status==='Success').length,'circle-check','green'],['最近失败',latest.filter(x=>['Failed','Timeout'].includes(x.r.status)).length,'triangle-alert','red']].map(([k,v,ic,tone])=>`<div class="stat tone-${tone}"><div class="stat-icon"><i data-lucide="${ic}"></i></div><div><span>${k}</span><strong>${v}</strong></div></div>`).join('');
const query=$('search').value.toLowerCase();
$('modelRows').innerHTML=sortModelRows(models.filter(x=>[x.s.name,x.k.name,x.m.name].join(' ').toLowerCase().includes(query))).map(modelRow).join('')||'<tr><td colspan="11" class="empty">暂无模型</td></tr>';
const todayModels=models.filter(x=>detectedToday(x.m.id)).sort((a,b)=>latestDetectionTime(b.m.id)-latestDetectionTime(a.m.id));
$('todayModelCount').textContent=todayModels.length;
$('todayModelRows').innerHTML=todayModels.map(modelRow).join('')||'<tr><td colspan="11" class="empty">今天还没有检测过的模型</td></tr>';
const favoriteModels=models.filter(x=>x.m.isFavorite);
$('favoriteModelCount').textContent=favoriteModels.length;
$('favoriteModelRows').innerHTML=favoriteModels.map(modelRow).join('')||'<tr><td colspan="11" class="empty">暂无收藏模型，点击模型操作末尾的星标图标添加</td></tr>';
$('runRows').innerHTML=runs.slice(0,12).map(r=>`<div class="run-entry"><div class="run-summary"><strong>#${r.id}</strong><span class="run-time" title="${esc(time(r.startedAt))}">${relativeTime(r.startedAt)}</span>${badge(r.status)}<span class="run-source">${r.source==='Manual'?'手动':'定时'}</span><span class="run-duration">${((new Date(r.completedAt||Date.now())-new Date(r.startedAt))/1000).toFixed(1)}s</span><div class="run-progress"><progress aria-label="任务 #${r.id} 检测进度" value="${r.completed}" max="${r.total||1}"></progress><span>${r.completed}/${r.total}</span></div><div class="run-actions">${['Queued','Running'].includes(r.status)?`<button class="icon-button" data-cancel="${r.id}" title="取消任务" aria-label="取消任务 #${r.id}"><i data-lucide="square"></i></button>`:''}</div></div><details class="run-details" data-reason-id="run-details-${r.id}"><summary><span>${r.total} 个检测 · ${new Set((r.targets||[]).map(t=>t.siteName)).size} 个站点</span>${r.failures?.length?`<span class="run-error-count">${r.failures.length} 项异常</span>`:''}</summary><div class="run-details-body">${runTargets(r)}${(r.failures||[]).map(f=>`<div class="run-failure"><span>${esc(f.siteName)} / ${esc(f.keyName)} / ${esc(f.modelName)}</span>${reasonContent(f.reason,`run-${r.id}-${f.id}`)}</div>`).join('')}${!(r.failures?.length)&&['Cancelled','Interrupted'].includes(r.status)?`<p class="run-failure">${r.status==='Cancelled'?'任务已取消，未完成的模型未产生检测结果':'服务中断，部分模型未完成检测'}</p>`:''}</div></details></div>`).join('')||'<p class="empty">暂无检测任务</p>';
$('resultRows').innerHTML=results.map(r=>`<tr><td>${time(r.startedAt)}</td><td>#${r.runId}</td><td>${esc(r.siteName)} / ${esc(r.keyName)}</td><td>${esc(r.modelName)}</td><td>${badge(r.status)}</td><td>${r.statusCode||'—'}</td><td>${(r.latencyMs/1000).toFixed(1)}s</td><td class="history-reason">${['Failed','Timeout','Cancelled','Interrupted'].includes(r.status)?reasonContent(failureReason(r),`result-${r.id}`):'—'}</td><td><button data-detail="${r.id}">详情</button><button data-detect-model="${r.modelId}">重测</button></td></tr>`).join('')||'<tr><td colspan="9" class="empty">暂无记录</td></tr>';
renderFingerprints();}
$('search').oninput=render;
function edit(title,fields,action){$('editorTitle').textContent=title;$('editorFields').innerHTML=fields.map(([name,label,type='text',value,options])=>type==='select'?`<label>${label}<select name="${name}">${(options||[]).map(([optValue,optLabel])=>`<option value="${esc(optValue)}" ${String(optValue)===String(value??'')?'selected':''}>${esc(optLabel)}</option>`).join('')}</select></label>`:`<label>${label}<input name="${name}" type="${type}" required ${value!=null?`value="${esc(value)}"`:''} ${type==='password'?'autocomplete="new-password"':''}></label>`).join('');editAction=action;$('editor').showModal();window.lucide?.createIcons();}
$('editorForm').onsubmit=async e=>{e.preventDefault();try{const values=Object.fromEntries(new FormData(e.target));const note=await editAction(values);$('editor').close();await refresh();if(typeof note==='string')message(note);}catch(e){message(e.message);}};
$('closeEditor').onclick=()=>$('editor').close();$('closeDetail').onclick=()=>$('detail').close();
$('addSite').onclick=()=>edit('添加站点',[['name','名称'],['baseUrl','Base URL','url'],['protocol','接口协议','select','auto',protocolOptions]],v=>api('/sites','POST',v));
function updateDetectionSettings() {
  const form = $('settingsForm');
  // Hidden the old hlwySettings fieldset if it exists
  const hlwySettings = form.querySelector('#hlwySettings');
  if (hlwySettings) hlwySettings.hidden = form.elements.detectionMethod.value !== 'hlwy';
}

// Initialize settings tabs
function initSettingsTabs() {
  const tabs = document.querySelectorAll('.settings-tab');
  const panels = document.querySelectorAll('.settings-panel');

  tabs.forEach(tab => {
    tab.addEventListener('click', (e) => {
      e.preventDefault();
      const panelId = tab.id.replace('Tab', 'Panel');
      const panel = $(panelId);

      // Update all tabs
      tabs.forEach(t => {
        t.classList.toggle('selected', t === tab);
        t.setAttribute('aria-selected', String(t === tab));
        t.tabIndex = t === tab ? 0 : -1;
      });

      // Update all panels
      panels.forEach(p => {
        p.hidden = p.id !== panelId;
      });
    });
    tab.addEventListener('keydown', (e) => {
      if (!['ArrowLeft', 'ArrowRight'].includes(e.key)) return;
      const list = [...tabs];
      const next = list[(list.indexOf(tab) + (e.key === 'ArrowRight' ? 1 : list.length - 1)) % list.length];
      next.click();
      next.focus();
    });
  });
}

// Initialize on page load
if (document.querySelector('.settings-tab')) {
  initSettingsTabs();
}

$('settingsForm').elements.detectionMethod.onchange=updateDetectionSettings;
let hlwyBaselineDirty = false;
async function refreshHlwyBaselines() {
  const data = await api('/hlwy/baselines');
  if (!hlwyBaselineDirty) $('hlwy-baseline').value = data.customJson;
  $('hlwyBaselineSummary').textContent = `当前使用${data.custom ? '自定义' : '默认'}基准（${data.models.length} 个）：${data.models.join('、')}。上游默认基准 ${data.defaultCount} 个。`;
}
$('hlwy-baseline').oninput = () => { hlwyBaselineDirty = true; };
$('hlwy-import').onchange = async e => {
  try {
    const file = e.target.files[0]; if (!file) return;
    if (file.size > 2000000) throw Error('基准文件不能超过 2 MB');
    $('hlwy-baseline').value = await file.text(); hlwyBaselineDirty = true;
    message('基准已载入，请点击保存基准');
  } catch (e) { message(e.message); }
};
$('updateHlwyBaselines').onclick = async e => {
  const button = e.currentTarget; button.disabled = true;
  $('hlwyUpdateStatus').textContent = '正在从上游下载基准…';
  try {
    const result = await api('/hlwy/baselines/update', 'POST', {});
    $('hlwyUpdateStatus').textContent = `已更新 ${result.count} 个默认基准；如正在使用自定义基准，可点击“恢复默认基准”切换。`;
    await refreshHlwyBaselines();
  } catch (e) { $('hlwyUpdateStatus').textContent = e.message; }
  finally { button.disabled = false; }
};
async function saveHlwyBaselines(json) {
  await api('/hlwy/baselines', 'PUT', { json });
  hlwyBaselineDirty = false;
  $('hlwy-import').value = '';
  await refreshHlwyBaselines();
  message(json.trim() ? '自定义基准已保存' : '已恢复默认基准');
}
$('hlwyBaselineForm').onsubmit = async e => {
  e.preventDefault();
  const button = e.submitter; if (button) button.disabled = true;
  try { await saveHlwyBaselines($('hlwy-baseline').value); }
  catch (e) { message(e.message); }
  finally { if (button) button.disabled = false; }
};
$('resetHlwyBaselines').onclick = async e => {
  if (!confirm('恢复默认基准将清除自定义基准，确认继续？')) return;
  const button = e.currentTarget; button.disabled = true;
  try { await saveHlwyBaselines(''); } catch (e) { message(e.message); }
  finally { button.disabled = false; }
};
$('settingsForm').onsubmit=async e=>{
    e.preventDefault();
    try {
        const data = Object.fromEntries([...new FormData(e.target)].map(([k,v])=>[k,['attributionLanguage','candyLanguage','candy2Language','candy3Language','craneRidingLanguage','craneRidingReasoningEffort','candyReasoningEffort','juiceReasoningEffort','detectionMethod','hlwyBaselinesJson'].includes(k)?v:Number(v)]));
        data.hlwyAntiTarget = e.target.elements.hlwyAntiTarget.checked;
        await api('/settings', 'PUT', data);
        message('设置已保存');
        await refresh();
    } catch(e) { message(e.message); }
};
document.addEventListener('click',async e=>{const b=e.target.closest('button');if(!b)return;const d=b.dataset;if(!['key','model','delete','detect','detectModel','detectKey','detectSite','cancel','detail'].some(k=>d[k]!==undefined))return;try{if(d.key)edit('添加 Key',[['name','Key 名称'],['value','API Key','password']],v=>api(`/sites/${d.key}/keys`,'POST',v));if(d.model)edit('添加模型',[['name','模型 ID']],v=>api(`/keys/${d.model}/models`,'POST',v));if(d.delete&&confirm('确认删除？此操作会删除下级配置，历史记录仍然保留。')){await api('/'+d.delete,'DELETE');await refresh();}if(d.detect||d.detectModel||d.detectKey||d.detectSite){b.disabled=true;await api('/detect','POST',{modelId:d.detectModel?Number(d.detectModel):null,keyId:d.detectKey?Number(d.detectKey):null,siteId:d.detectSite?Number(d.detectSite):null});message('检测任务已加入队列');await refresh();}if(d.cancel){await api(`/runs/${d.cancel}/cancel`,'POST',{});message('已请求取消');}if(d.detail){const r=results.find(x=>x.id===Number(d.detail))||recentModelResults.find(x=>x.id===Number(d.detail));const report=r.attributionJson?JSON.parse(r.attributionJson):null;$('detailTitle').textContent='检测详情';const challenges=JSON.parse(r.responsesJson||'[]');$('detailBody').innerHTML=`<div class="detail-head"><div><div class="detail-model">${esc(r.modelName)}</div><div class="muted">${esc(r.siteName)} / ${esc(r.keyName)} · ${time(r.startedAt)} · 批次 #${r.runId}</div></div>${badge(r.status)}</div><div class="detail-metrics"><div><span>${report?.Method==='hlwy'?'统计检测耗时':'总耗时'}</span><strong>${(r.latencyMs/1000).toFixed(1)}s</strong></div><div><span>Juice（模型自报）</span><strong class="probe-${esc(r.juiceStatus || 'pending')}" title="${esc(juiceTooltip(r))}">${juiceLabel(r)}</strong></div><div><span>糖果</span><strong>${candySummary(r)}</strong></div></div><details><summary>Juice 题目、回复与错误</summary><pre>${esc(juiceTooltip(r))}</pre></details><details><summary>糖果题目与回复</summary><pre>${esc(candyTooltip(r))}</pre></details>${r.error?`<p class="inline-error">${esc(r.error)}</p>`:''}${report?`${renderDetectionReport(report)}`:''}${challenges.length?`<h2>挑战与响应</h2>${challenges.map((o,i)=>`<details><summary><span>第 ${i+1} 题 · ${o.ExpectedCount} 个整数</span><span class="muted">${((o.DurationMs||0)/1000).toFixed(1)}s</span></summary>${o.Error?`<p class="inline-error">${esc(o.Error)}</p>`:''}<p>${esc(o.Prompt)}</p><pre>${esc(o.Text)}</pre></details>`).join('')}`:''}`;$('detail').showModal();window.lucide?.createIcons();if(report?.Method==='hlwy')$('exportHlwyBaseline').onclick=()=>{const url=URL.createObjectURL(new Blob([JSON.stringify([report.Baseline],null,2)],{type:'application/json'}));const a=document.createElement('a');a.href=url;a.download='hlwy-baseline.json';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);};}}catch(e){message(e.message);}finally{b.disabled=false;}});
// Initialize after all probe renderers and UI extensions have loaded.
document.addEventListener('DOMContentLoaded',()=>{session().catch(e=>message(e.message));setInterval(()=>{if(!$('application').hidden)refresh().catch(e=>message(e.message));},5000);});

function scoreBar(value, digits = 2) {
    const pct = Math.max(0, Math.min(100, (value || 0) * 100));
    return `<div class="score"><div class="bar"><i style="width:${pct.toFixed(1)}%"></i></div><span>${((value || 0) * 100).toFixed(digits)}%</span></div>`;
}
function renderDetectionReport(report) {
    if (report.Engine === 'v6') return renderV6Report(report);
    const hlwy = report.Method === 'hlwy';
    return `<h2>${hlwy ? 'HLWY 随机数统计指纹' : 'ModelTrace 候选模型'}</h2><p class="muted">有效回答 ${report.UsedOutputs}${hlwy ? ` / ${report.Requested} 次采样 · 反针对${report.AntiTarget ? '开启' : '关闭'} · 众数 ${report.Baseline.stats.mode}` : `${report.ModelTrace?.candidate_bank_count > 1 ? ' · 多库联合归因' : ''} · 校准 β ${report.Beta.toFixed(2)}`}</p>${hlwy ? '<p class="notice info">匹配度不代表身份概率；仅在当前基准集合内比较。模型版本、采样设置及样本量会影响结果。</p><button id="exportHlwyBaseline" type="button"><i data-lucide="download"></i>导出本次采样为基准（仅用于可信来源）</button>' : ''}<div class="table-wrap bordered"><table><thead><tr><th>模型</th><th>${hlwy ? '余弦相似度 / JS 散度 / 众数匹配' : '家族'}</th><th>${hlwy ? '匹配度' : '概率'}</th></tr></thead><tbody>${report.Candidates.map(c=>`<tr><td>${esc(c.DisplayName)}</td><td>${hlwy ? `${(c.Cosine*100).toFixed(2)}% / ${c.JsDivergence.toFixed(4)} / ${(c.ModeScore*100).toFixed(0)}%` : `<span class="pill">${esc(c.Family)}</span>`}</td><td>${scoreBar(detectionScore(c))}</td></tr>`).join('')}</tbody></table></div>${hlwy ? '' : '<h2>家族概率</h2><div class="prob-list">' + Object.entries(report.Families).map(([k,v])=>`<div class="prob-item"><span>${esc(k)}</span>${scoreBar(v)}</div>`).join('') + '</div>'}`;
}
// ModelTrace v6 (Absolute-Dominance): known-model probabilities plus the open-set "unknown" mass always sum to 1.
function renderV6Report(report) {
    const mt = report.ModelTrace || {};
    const percent = v => `${((v || 0) * 100).toFixed(1)}%`;
    const similarity = new Map((mt.results || []).map(row => [row.model, row.profile_similarity]));
    const rows = [...report.Candidates.map(c => ({ c, p: c.Probability })), { unknown: true, p: report.UnknownProbability || 0 }].sort((a, b) => b.p - a.p);
    const accepted = report.Decision === 'accept';
    const point = { relaxed: '宽松召回档', default: '默认平衡档', strict: '严格高精档' }[mt.operating_point] || mt.operating_point || '默认平衡档';
    const th = mt.thresholds || {};
    const decision = accepted
        ? `<p class="notice info">归因通过：${esc(mt.accepted_model_name || report.Candidates[0]?.DisplayName)}（绝对概率 ${percent(mt.probability)}，领先次优 ${Number(mt.rival_dominance_ratio || 0).toFixed(2)}×，库外概率 ${percent(report.UnknownProbability)}）</p>`
        : `<p class="notice">拒绝归因：${esc(report.RejectReason || '未达显著优势阈值')}</p>`;
    const table = rows.map((row, i) => row.unknown
        ? `<tr class="unknown-row"><td>${i + 1}</td><td><strong>未知 / 库外模型</strong></td><td>—</td><td>${scoreBar(row.p)}</td><td>—</td></tr>`
        : `<tr class="${accepted && row.c.Model === report.AcceptedModel ? 'winner' : ''}"><td>${i + 1}</td><td>${esc(row.c.DisplayName)}</td><td><span class="pill">${esc(row.c.Family)}</span></td><td>${scoreBar(row.p)}</td><td>${similarity.has(row.c.Model) ? percent(similarity.get(row.c.Model)) : '—'}</td></tr>`).join('');
    const families = Object.entries(report.Families).map(([k, v]) => `<div class="prob-item"><span>${esc(k)}</span>${scoreBar(v)}</div>`).join('')
        + `<div class="prob-item"><span>未知 / 库外</span>${scoreBar(report.UnknownProbability)}</div>`;
    const custom = report.CustomMatch;
    const customSection = custom ? `<h2>自定义库联合匹配</h2><p class="muted">${custom.BankCount} 个自定义库与内置旧版库（ModelTrace 55a2e4a）在旧版特征空间中闭集匹配 · 校准 β ${Number(custom.Beta).toFixed(2)}。该结果不参与 v6 判定，概率仅在候选集合内比较。</p><div class="table-wrap bordered"><table><thead><tr><th>模型</th><th>来源</th><th>概率</th></tr></thead><tbody>${custom.Candidates.slice(0, 10).map(c => `<tr><td>${esc(c.DisplayName)}</td><td><span class="pill">${c.Custom ? '自定义' : '内置旧版'}</span> <span class="pill">${esc(c.Family)}</span></td><td>${scoreBar(c.Probability)}</td></tr>`).join('')}</tbody></table></div>` : '';
    return `<h2>ModelTrace v6 归因</h2>${decision}<p class="muted">有效回答 ${report.UsedOutputs} · Absolute-Dominance v6 · ${esc(point)}（绝对概率 ≥ ${percent(th.tau_abs)}，领先次优 ≥ ${Number(th.dom_rival || 0).toFixed(2)}×，领先库外 ≥ ${Number(th.dom_u || 0).toFixed(2)}×）</p><div class="table-wrap bordered"><table><thead><tr><th>排序</th><th>候选模型</th><th>家族</th><th>归因概率</th><th>分布相似度</th></tr></thead><tbody>${table}</tbody></table></div><h2>家族概率</h2><div class="prob-list">${families}</div><p class="muted">仅对指纹库内的模型归因；库外或置信度不足时拒绝归因。gpt-6.1-sol 与 gpt-6-astra 输出分布非常接近，两者之间的分辨可能不准确。Claude Code 的系统提示词会影响模型偏好。</p>${customSection}`;
}

