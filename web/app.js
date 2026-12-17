'use strict';
const $ = selector => document.querySelector(selector);
const root = $('#root'), dialog = $('#modal'), notice = $('#notice');
const encode = value => String(value ?? '').replace(/[&<>"']/g, c =>
    ({'&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;'})[c]);
let language = localStorage.getItem('language') || (navigator.language.startsWith('ru') ? 'ru' : 'en');
const t = (ru, en) => language === 'ru' ? ru : en;
const editor = () => ['Administrator','Editor'].includes(me.role);
const admin = () => me.role === 'Administrator';
const roleName = role => ({Reader:t('Читатель','Reader'), Editor:t('Редактор','Editor'),
    Administrator:t('Администратор','Administrator')})[role] || role;
let me, active, draft, doc, dirty, stale, tab, csrf, hideNotice, working = false, logKind = 'routing';
const brand = '<div class="brand"><svg aria-hidden="true"><use href="#mark"/></svg><div>Sender Routing<small>Exchange Server</small></div></div>';
const langButton = () => `<button type="button" class="dark" data-do="lang" aria-label="Language">${t('EN','RU')}</button>`;
const routes = () => Array.from(doc.querySelectorAll('routingRules > rule'));
const serialize = xml => new XMLSerializer().serializeToString(xml);
function parse(xml) {
    const data = new DOMParser().parseFromString(xml, 'application/xml');
    if (data.documentElement.nodeName !== 'configuration') throw Error(t('Ошибка XML','Invalid XML'));
    return data;
}
function section(name, data = doc) {
    return data.querySelector('configuration > ' + name) || data.documentElement.appendChild(data.createElement(name));
}
function toast(text, error = false) {
    clearTimeout(hideNotice);
    if (dialog.open && error) {
        const node = dialog.querySelector('.error');
        if (node) { node.textContent = text; return; }
    }
    notice.textContent = text;
    notice.className = error ? 'error' : '';
    notice.hidden = false;
    hideNotice = setTimeout(() => { notice.hidden = true; }, 5500);
}
const ruErrors = new Map([
    ["Restart incomplete. Check MSExchangeTransport on the server and start it manually if stopped.",
        "Перезапуск не завершён. Проверьте MSExchangeTransport на сервере и запустите службу вручную, если она остановлена."],
    ["Access denied.", "Доступ запрещён."],
    ["Wait for the current operation to finish.", "Дождитесь завершения текущей операции."],
    ["Request failed.", "Не удалось выполнить запрос."],
    ["Management operation failed.", "Не удалось выполнить операцию управления."],
    ["Operation failed. Check credentials, permissions and server status.", "Операция не выполнена. Проверьте учётные данные, права доступа и состояние сервера."],
    ["The active configuration or draft has changed. Reload and review.", "Конфигурация или черновик изменились. Загрузите их заново и проверьте отличия."],
    ["Cannot remove the last administrator.", "Нельзя удалить последнего администратора."],
    ["Unknown domain account or group.", "Доменная учётная запись или группа не найдена."],
    ["Unknown assignment.", "Назначение роли не найдено."],
    ["A domain account or group is required.", "Укажите пользователя или группу домена."],
    ["Unknown configuration version.", "Версия конфигурации не найдена."],
    ["Corrupted draft.", "Черновик повреждён."],
    ["Invalid or unsafe XML.", "Недопустимый или небезопасный XML."],
    ["Configuration is too large.", "Проверьте размер конфигурации. Максимум 524 288 символов."],
    ["Invalid recipients.", "Проверьте адреса и количество получателей."],
    ["Invalid log rotation limit.", "Проверьте размер журнала и число файлов."],
    ["Invalid local domain.", "Недопустимый локальный домен."],
    ["Invalid rule attribute.", "Проверьте поля и длину значений правила."],
    ["Unexpected whitespace in routing pattern.", "Удалите пробелы из шаблона адреса."],
    ["Alias must be an address or @domain.", "Укажите полный адрес или @домен для алиаса."],
    ["Invalid connector address space.", "Проверьте адресное пространство коннектора."],
    ["Invalid connector port or SMTP address space.", "Проверьте порт и адресное пространство SMTP."],
    ["Invalid smart host.", "Проверьте адрес Smart Host."],
    ["This SMTP address space is already in use.", "Это адресное пространство SMTP уже занято."],
    ["A connector with this name exists. Verify its settings.", "Коннектор с таким именем уже есть. Проверьте его параметры."],
    ["Cannot enumerate Send Connectors.", "Не удалось получить список исходящих коннекторов."],
    ["Exchange rejected the Send Connector.", "Exchange отклонил создание коннектора."],
    ["MSExchangeTransport is not running.", "Служба MSExchangeTransport не запущена."],
    ["Timeout. Check MSExchangeTransport on the server.", "Превышено время ожидания. Проверьте MSExchangeTransport."],
    ["Start failed. Check MSExchangeTransport on the server.", "Ошибка запуска. Проверьте MSExchangeTransport."],
    ["Invalid credentials or access denied.", "Неверные учётные данные или доступ запрещён."],
    ["The generated connector name exceeds 64 characters.", "Имя коннектора длиннее 64 символов."],
    ["Invalid log level.", "Проверьте уровень журналирования."],
    ["Invalid rule enabled flag.", "Проверьте флаг включения правила."],
    ["HTTPS request failed.", "Ошибка запроса HTTPS."]
]);
async function api(action, values = {}) {
    const response = await fetch('/api', {
        method:'POST', credentials:'same-origin', cache:'no-store', redirect:'error',
        headers:{'Content-Type':'application/json', ...(csrf ? {'X-CSRF-Token':csrf} : {})},
        body: JSON.stringify({action,...values})
    });
    if (response.status === 401 && action !== 'login') {
        login();
        throw Error(t('Сеанс завершён. Войдите снова.', 'Session expired. Sign in again.'));
    }
    if (response.status === 429) throw Error(t('Повторите через минуту.', 'Try again in one minute.'));
    const data = await response.json();
    if (!data.ok || !response.ok) throw Error((language === 'ru' && ruErrors.get(data.error)) || data.error || t('Ошибка запроса','Request failed'));
    return data;
}
function field(key, label, value='', type='text', required=false, hint='') {
    return `<label>${encode(label)}<input name="${key}" type="${type}" value="${encode(value)}"
        placeholder="${encode(hint)}" ${required?'required':''} ${type==='password'?'autocomplete="current-password"':''}></label>`;
}
const check = (key, label, on) => `<label class="check"><input name="${key}" type="checkbox" ${on?'checked':''}>${label}</label>`;
const button = (action, label, cls='', index='', disabled=false) =>
    `<button type="button" data-do="${action}" data-i="${index}" class="${cls}" ${disabled?'disabled':''}>${label}</button>`;
function login() {
    me = csrf = active = draft = doc = null;
    dirty = stale = false;
    tab = 'rules';
    dialog.close();
    dialog.replaceChildren();
    document.documentElement.lang = language;
    root.innerHTML = `<div class="login"><section><div class="row">${brand}${langButton()}</div>
        <form class="panel stack" id="login" method="post">
        <div><h1>${t('Вход в управление','Sign in')}</h1><p class="muted">${encode(location.host)}</p></div>
        <label>${t('Доменная учётная запись','Domain account')}<input name="user" required autocomplete="username" placeholder="DOMAIN\\user"></label>
        ${field('password',t('Пароль','Password'),'','password',true)}
        <button class="primary">${t('Войти','Sign in')}</button></form></section></div>`;
}
async function load() {
    active = await api('read');
    draft = editor() ? await api('draft') : {...active, revision:''};
    stale = active.version !== draft.version;
    doc = parse(stale ? active.xml : draft.xml);
    dirty = false;
}
const paths = {
    rules:'M4 5h16M4 12h16M4 19h16M9 3v4m7 3v4M7 17v4',
    test:'M3 4l18 8-18 8 3-8-3-8Zm3 8h15',
    history:'M3 12a9 9 0 1 1 3 7M3 5v7h6m3-5v5l4 2',
    logs:'M5 3h14v18H5zM9 8h6m-6 4h6m-6 4h4',
    settings:'M3 6h18M3 18h18M5 6a3 3 0 1 0 6 0 3 3 0 1 0-6 0m8 12a3 3 0 1 0 6 0 3 3 0 1 0-6 0',
    access:'M12 2l9 4v5c0 6-5 9-9 11-4-2-9-5-9-11V6l9-4Zm-4 9 3 3 5-6',
    exchange:'M3 4h18v6H3zM3 14h18v6H3zM7 7h1m-1 10h1'
};
async function render(next = tab) {
    document.documentElement.lang = language;
    const tabs = {rules:t('Правила','Rules'), test:t('Проверка','Test routing'),
        ...(editor()?{history:t('История','History')}:{}), logs:t('Журналы','Logs'),
        ...(admin()?{settings:t('Настройки','Settings'), access:t('Доступ','Access'), exchange:'Exchange'}:{})};
    tab = Object.hasOwn(tabs,next) ? next : 'rules';
    root.innerHTML = `<div class="layout"><aside>${brand}<nav>
        ${Object.entries(tabs).map(([id,title]) => `<button data-do="tab" data-i="${id}" class="${id===tab?'active':''}">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="${paths[id]}"/></svg>${title}</button>`).join('')}</nav>
        <footer>${encode(me.user)}<br><small>${roleName(me.role)}</small><div class="row">${langButton()}
        ${button('logout',t('Выйти','Sign out'),'dark')}</div></footer></aside>
        <section class="content"><div class="top row"><div><small>${encode(location.host)}</small>
        <h1>${tabs[tab]}</h1></div><div class="tools">${button('reload',t('Обновить','Refresh'))}</div></div>
        <div class="stack" id="view"></div></section></div>`;
    const view = $('#view');
    if (editor() && ['rules','settings','test'].includes(tab)) {
        view.innerHTML = `<div class="row"><div class="tools">
           <span class="pill ${dirty || draft.revision && !stale ? 'draft':''}">${dirty ? t('Есть изменения','Unsaved changes') :
           draft.revision && !stale ? t('Черновик','Draft') : t('Опубликовано','Published')}</span>
           <small>${t('Версия','Version')} ${encode(active.version.slice(0,8))}</small></div>
           <div class="tools">${button('save',t('Сохранить черновик','Save draft'),'', '', !dirty)}
           ${button('publish',t('Опубликовать','Publish'),'primary','',dirty || !draft.revision || stale)}</div></div>
           ${stale ? `<div class="warning row">${t('Черновик устарел. Показана действующая версия.','Draft is stale. Showing the active version.')}
           ${button('rebase',t('Перенести правила черновика','Restore draft rules'))}</div>` : ''}`;
    }
    await ({rules:showRules,test:showTest,logs:showLogs,history:showHistory,
        settings:showSettings,access:showAccess,exchange:showExchange})[tab](view);
}
function showRules(view) {
    const list = routes();
    view.insertAdjacentHTML('beforeend',`<div class="row">
        <input id="filter" type="search" aria-label="${t('Поиск','Search')}" placeholder="${t('Поиск по адресу, имени или маршруту','Search by address, name or route')}">
        <div class="tools"><small id="count"></small>${editor()?button('edit',t('+ Правило','+ Add rule'),'primary','-1'):''}</div></div>
        <div id="table" class="panel table"></div>
        <small>${t('Для каждого получателя действует первое совпавшее правило.','The first matching rule applies to each recipient.')}</small>`);
    function draw() {
        const query = $('#filter').value.toLowerCase();
        let count = 0;
        const rows = list.map((r,i) => {
            if (![...r.attributes].some(a => a.value.toLowerCase().includes(query))) return '';
            ++count;
            const value = key => encode(r.getAttribute(key));
            const on = (r.getAttribute('enabled') || 'true').toLowerCase() !== 'false';
            return `<tr><td>${i+1}</td><td><strong>${value('name') || '—'}</strong><small>${on?t('Активно','Enabled'):t('Выключено','Disabled')}</small></td>
                <td>${value('senderAddress') || value('senderDomain')}</td>
                <td>${value('recipientAddress') || value('recipientDomain') || t('Любой','Any')}</td>
                <td>${value('addressSpace') || '—'}<small>${value('sendAsAlias')}</small></td>
                ${editor()?`<td>${button('up','↑','',i,!i || !!query)} ${button('down','↓','',i,i===list.length-1 || !!query)}
                ${button('edit',t('Изменить','Edit'),'',i)}</td>`:''}</tr>`;
        }).join('');
        $('#count').textContent = count + ' / ' + list.length;
        $('#table').innerHTML = rows ? `<table><thead><tr><th>№</th><th>${t('Правило','Rule')}</th>
            <th>${t('Отправитель','Sender')}</th><th>${t('Получатель','Recipient')}</th>
            <th>${t('Маршрут / Алиас','Route / Alias')}</th>${editor()?'<th></th>':''}</tr></thead>
            <tbody>${rows}</tbody></table>` : `<div class="empty">${t('Правил нет','No rules found')}</div>`;
        for (const control of document.querySelectorAll('[data-do="up"],[data-do="down"]')) {
            control.ariaLabel = control.dataset.do === 'up' ? t('Выше','Move up') : t('Ниже','Move down');
        }
    }
    $('#filter').oninput = draw;
    draw();
}
function modal(title, body, submit, label, extra='') {
    dialog.innerHTML = `<form id="${submit}" class="stack" method="post"><h2>${title}</h2>${body}
        <p class="error" role="alert"></p><div class="tools">${extra}${button('cancel',t('Отмена','Cancel'))}
        <button class="primary">${label}</button></div></form>`;
    dialog.showModal();
    dialog.onclose = () => { if (!dialog.open) dialog.replaceChildren(); };
}
const ruleFields = () => ({name:t('Название','Name'), senderAddress:t('Адрес отправителя','Sender address'),
    senderDomain:t('Домен отправителя','Sender domain'), recipientAddress:t('Адрес получателя','Recipient address'),
    recipientDomain:t('Домен получателя','Recipient domain'),addressSpace:t('Адресное пространство','Address space'),
    sendAsAlias:t('Алиас','Send as alias'), smartHost:t('Смарт-хост (справочно)','Smart host (reference only)')});
function editRule(index) {
    const r = routes()[index] || doc.createElement('rule');
    const on = (r.getAttribute('enabled') || 'true').toLowerCase() !== 'false';
    modal(index < 0 ? t('Новое правило','New rule') : t('Изменение правила','Edit rule'),
        `<input type="hidden" name="index" value="${index}"><div class="grid">
        ${Object.entries(ruleFields()).map(([key,title])=>field(key,title,r.getAttribute(key))).join('')}</div>
        ${check('enabled', t('Включено','Enabled'),on)}
        <small>${t('Маски * и ? доступны в адресах и доменах. Адрес имеет приоритет над доменом.',
        'Use * and ? in addresses and domains. An address takes precedence over a domain.')}</small>`,
        'rule',t('Применить','Apply'),index<0?'':button('delete',t('Удалить','Delete'),'danger',index) +
        button('copy',t('Копировать','Duplicate'),'',index));
}

function showTest(view) {
    view.insertAdjacentHTML('beforeend',`<form id="test" class="panel stack narrow">
        <p>${t('Проверка использует открытые правила, включая несохранённые изменения. Письмо не отправляется.',
        'Simulate the rules on screen, including unsaved edits. No mail is sent.')}</p>
        <div class="grid">${field('envelope','MAIL FROM (P1)','','text',false,'user@example.org')}
        ${field('from','From (P2)')}${field('sender','Sender')}
        ${field('recipients',t('Получатели через запятую','Comma-separated recipients'),'','text',true)}</div>
        <div><button class="primary">${t('Проверить маршрут','Test routing')}</button></div></form>
        <div id="result" class="stack"></div>`);
}
function displayResult(result, recipients) {
    const unchanged = t('без изменений','unchanged');
    $('#result').innerHTML = `<div class="panel stack"><p>MAIL FROM → <strong>${encode(result.Envelope || unchanged)}</strong>
        <br>From → <strong>${encode(result.From || unchanged)}</strong></p>
        ${result.Routes.map((r,i) => `<div class="row"><strong>${encode(recipients[i].trim())}</strong>
        <span>${r.Rule < 0 ? '' : '#' + (r.Rule + 1) + ' · ' + encode(routes()[r.Rule].getAttribute('name'))}</span>
        <span class="pill">${encode(r.Local ? t('Локальный','Local') : r.AddressSpace || t('По умолчанию','Default'))}</span></div>`).join('')}</div>`;
}
async function showLogs(view) {
    const {text} = await api('logs',{kind:logKind});
    view.innerHTML = `<div class="row"><div class="tools">${button('routing',t('Маршрутизация','Routing'),logKind==='routing'?'primary':'')}
        ${button('audit',t('Аудит','Audit'),logKind==='audit'?'primary':'')}</div>
        ${admin() && logKind==='routing' ? button('clear',t('Очистить журналы маршрутизации','Clear routing logs'),'danger') : ''}</div>
        <pre class="log">${encode(text || t('Журнал пуст.','No log entries.'))}</pre>`;
    $('.log').scrollTop = $('.log').scrollHeight;
}
async function showHistory(view) {
    const {versions} = await api('history');
    view.innerHTML = `<div class="panel stack"><p>${admin()?t('Восстанавливается вся конфигурация маршрутизации.','Rollback restores the full routing configuration.'):
        t('Восстанавливаются только правила и алиасы.','Rollback restores only rules and aliases.')}</p>
        ${versions.map(id => `<div class="row"><code>${encode(id)}</code>
            ${button('rollback',t('Восстановить','Restore'),'',encode(id))}</div>`).join('') || t('Нет сохранённых версий.','No saved versions.')}</div>`;
}
const switches = () => ({
    enableSendAsAlias:[true,t('Автоматическое определение алиаса','Detect aliases automatically')],
    enableSenderBasedRouting:[true,t('Маршрутизация по отправителю','Sender-based routing')],
    bypassLocalRecipients:[true,t('Пропускать локальных получателей','Bypass local recipients')],
    routeByHeaderFrom:[false,t('Использовать заголовок From (P2)','Match the From header (P2)')],
    validateProxyAddresses:[true,t('Сопоставлять домен алиаса с доменом From','Compare alias domain with From domain')],
    blockIfNoAlias:[false,t('При несовпадении пропускать замену алиаса, сохраняя маршрут','On mismatch skip alias rewrite and keep routing')]
});
function showSettings(view) {
    const get = (key, fallback) => doc.querySelector(key)?.textContent || String(fallback);
    view.insertAdjacentHTML('beforeend',`<form id="settings" class="stack narrow"><div class="panel stack">
        <h2>${t('Обработка писем','Mail processing')}</h2>
        ${Object.entries(switches()).map(([key,[def,title]])=>check(key,title,get(key,def).toLowerCase()==='true')).join('')}
        <label>${t('Локальные домены, по одному в строке','Local domains, one per line')}
        <textarea name="domains" rows="4">${encode([...doc.querySelectorAll('localDomains domain')].map(n=>n.textContent).join('\n'))}</textarea></label>
        </div><div class="panel stack"><h2>${t('Журналирование','Logging')}</h2>
        ${check('enableFileLogging',t('Запись в файл','Enable file logging'),get('enableFileLogging',false).toLowerCase()==='true')}
        <label>${t('Уровень','Log level')}<select name="logLevel">
        ${['None','Error','Warning','Info','Debug','Verbose'].map(level=>
            `<option ${get('logLevel','Info').toLowerCase()===level.toLowerCase()?'selected':''}>${level}</option>`).join('')}</select></label>
        <div class="grid">${field('maxLogFileSizeMB',t('Размер файла, МБ','File size, MB'),get('maxLogFileSizeMB',10),'number',true)}
        ${field('maxLogFiles',t('Число архивов','Archive count'),get('maxLogFiles',5),'number',true)}</div>
        <button>${t('Применить к черновику','Apply to draft')}</button></div></form>`);
}
function updateSettings(data) {
    function put(group,key,value) {
        const node = section(group);
        const child = node.querySelector(key) || node.appendChild(doc.createElement(key));
        child.textContent = value;
    }
    for (const key of Object.keys(switches())) put('settings',key,Boolean(data[key]));
    put('logging','enableFileLogging',Boolean(data.enableFileLogging));
    for (const key of ['logLevel','maxLogFileSizeMB','maxLogFiles']) put('logging',key,data[key]);
    const domains = section('localDomains');
    domains.replaceChildren();
    for (const item of data.domains.split(/\s+/).filter(Boolean)) {
        domains.appendChild(doc.createElement('domain')).textContent = item;
    }
}
async function showAccess(view) {
    const {roles} = await api('roles');
    view.innerHTML = `<div class="panel stack"><h2>${t('Пользователи и группы AD','AD users and groups')}</h2>
        <small>${t('После изменения прав потребуется повторный вход.','Changing role assignments signs out web sessions.')}</small>
        <form class="stack" id="grant"><div class="grid">${field('account',t('Пользователь или группа','User or group'),'','text',true,'DOMAIN\\name')}
        <label>${t('Роль','Role')}<select name="role">${['Reader','Editor','Administrator'].map(r=>
        `<option value="${r}">${roleName(r)}</option>`).join('')}</select></label></div>
        <div><button class="primary">${t('Назначить','Assign role')}</button></div></form></div>
        <div class="panel stack">${Object.entries(roles).map(([id,role])=>`<div class="row"><code>${encode(id)}</code>
        <strong>${encode(roleName(role))}</strong>${button('revoke',t('Отозвать','Revoke'),'danger',encode(id))}</div>`).join('')}</div>`;
}
function showExchange(view) {
    view.innerHTML = `<div class="panel stack narrow"><h2>Send Connector</h2>
        <p>${t('Коннектор создаётся в организации Exchange с этим сервером в качестве источника.',
        'The connector is created in the Exchange organization with this node as its source server.')}</p>
        <form class="stack" id="connector">${field('host','Smart host','','text',true)}
        <div class="grid">${field('port',t('Порт','Port'),'25','number',true)}
        ${field('addressSpace',t('Адресное пространство','Address space'),'','text',true,'route-relay.local')}</div>
        <div><button>${t('Создать коннектор','Create connector')}</button></div></form></div>
        <div class="panel stack narrow"><h2>MSExchangeTransport</h2>
        <p>${t('Перезапуск временно прерывает обработку писем. Для публикации правил он не требуется.',
        'Restarting temporarily interrupts mail processing. Publishing rules does not require a restart.')}</p>
        <div>${button('restart',t('Перезапустить транспорт','Restart transport'),'danger')}</div></div>`;
}
function confirmPrivileged(action, values = {}) {
    modal(action === 'restart' ? t('Перезапустить MSExchangeTransport?','Restart MSExchangeTransport?') :
        t('Создать Send Connector?','Create Send Connector?'),
        `<p>${encode(me.user)} · ${encode(location.hostname)}</p>
        ${Object.entries(values).map(([k,v])=>`<label>${encode(k)}<input readonly name="${encode(k)}" value="${encode(v)}"></label>`).join('')}
        ${field('password',t('Подтвердите пароль','Confirm your password'),'','password',true)}`,
        'confirm-' + action,t('Подтвердить','Confirm'));
}
function review() {
    // Compare XML values and positions, independent of comments and whitespace.
    function describe(xml) {
        const data = parse(xml), entries = new Map();
        for (const section of ['settings','logging','localDomains','routingRules']) {
            [...data.querySelectorAll(section+' > *')].forEach((el,i) => {
                const key = section + '/' + (['rule','domain'].includes(el.tagName) ? i+1 : el.tagName);
                entries.set(key, el.tagName === 'rule' ? [...el.attributes].map(a=>a.name+'='+a.value).join(' ') : el.textContent);
            });
        }
        return entries;
    }
    const before = describe(active.xml), after = describe(serialize(doc));
    const changes = [...new Set([...before.keys(),...after.keys()])].filter(k=>before.get(k)!==after.get(k));
    modal(t('Проверка изменений','Review changes'),`<pre>${encode(changes.map(key=>
        `${key}\n− ${before.get(key) ?? '—'}\n+ ${after.get(key) ?? '—'}`).join('\n\n') ||
        t('Нет изменений значений.','No value changes.'))}</pre>`,'publish',t('Опубликовать','Publish'));
}
function discard() {
    return !dirty || confirm(t('Отменить несохранённые изменения?', 'Discard unsaved changes?'));
}
async function handleClick(action, key) {
    const i = Number(key), list = doc ? routes() : [];
    switch (action) {
        case 'lang':
            language = t('en','ru');
            localStorage.setItem('language',language);
            return me ? render() : login();
        case 'logout':
            if (discard()) { try { await api('logout'); } finally { login(); } }
            return;
        case 'tab': return render(key);
        case 'reload': if (!discard()) return; await load(); return render();
        case 'cancel': dialog.close(); return;
        case 'edit': return editRule(i);
        case 'up': list[i-1].before(list[i]); break;
        case 'down': list[i+1].after(list[i]); break;
        case 'copy': list[i].after(list[i].cloneNode(true)); dialog.close(); break;
        case 'delete':
            if (!confirm(t('Удалить правило?', 'Delete rule?'))) return;
            list[i].remove(); dialog.close(); break;
        case 'save': {
            if (stale && !confirm(t('Заменить устаревший черновик?', 'Overwrite the stale draft?'))) return;
            const saved = await api('save',{xml:serialize(doc),version:active.version,revision:draft.revision});
            draft = {xml:serialize(doc),version:active.version,revision:saved.revision};
            dirty = stale = false;
            toast(t('Черновик сохранён','Draft saved'));
            return render();
        }
        case 'rebase':
            if (!discard()) return;
            section('routingRules').replaceWith(doc.importNode(section('routingRules',parse(draft.xml)),true));
            stale = false;
            break;
        case 'publish': return review();
        case 'rollback':
            if (!discard() || !confirm(t('Восстановить версию ','Restore version ')+key+'?')) return;
            await api('rollback',{version:active.version,target:key});
            await load(); toast(t('Версия восстановлена','Version restored')); return render('rules');
        case 'routing': case 'audit': logKind = action; return render();
        case 'clear':
            if (!confirm(t('Удалить файлы журнала маршрутизации?', 'Delete routing log files?'))) return;
            await api('clear'); return render();
        case 'revoke':
            if (!confirm(t('Отозвать права для ', 'Revoke permissions for ')+key+'?')) return;
            await api('revoke',{sid:key}); return login();
        case 'restart': return confirmPrivileged('restart');
        default: return;
    }
    dirty = true;
    return render();
}
async function submit(form) {
    const data = Object.fromEntries(new FormData(form));
    form.querySelectorAll('[type=password]').forEach(input=>{ input.value=''; });
    switch (form.id) {
        case 'login':
            me = await api('login', data);
            csrf = me.csrf;
            await load(); return render();
        case 'rule': {
            if (!data.senderDomain.trim() && !data.senderAddress.trim())
                throw Error(t('Укажите адрес или домен отправителя.','Enter a sender address or domain.'));
            const rule = doc.createElement('rule');
            for (const k of Object.keys(ruleFields())) if (data[k].trim()) rule.setAttribute(k,data[k].trim());
            rule.setAttribute('enabled',Boolean(data.enabled));
            if (data.index==='-1') section('routingRules').appendChild(rule);
            else routes()[Number(data.index)].replaceWith(rule);
            dialog.close(); dirty = true; return render();
        }
        case 'test': {
            const response = await api('test',{...data,xml:serialize(doc)});
            return displayResult(JSON.parse(response.result),data.recipients.split(','));
        }
        case 'settings': updateSettings(data); dirty = true; return render('rules');
        case 'publish':
            await api('publish',{version:active.version,revision:draft.revision});
            dialog.close(); await load(); toast(t('Правила опубликованы','Rules published')); return render();
        case 'grant':
            if (confirm(t('Назначить роль для ','Assign role to ')+data.account+'?')) {
                await api('grant', data); login();
            }
            return;
        case 'connector': return confirmPrivileged('connector',data);
        case 'confirm-restart': case 'confirm-connector':
            await api(form.id.slice(8),data);
            dialog.close(); toast(t('Операция выполнена','Operation completed')); return;
    }
}
async function perform(callback) {
    if (working) return;
    working = true;
    document.body.setAttribute('aria-busy','true');
    try { await callback(); }
    catch (error) { toast(error.message,true); }
    finally { working = false; document.body.removeAttribute('aria-busy'); }
}
document.addEventListener('click', event => {
    const control = event.target.closest('button[data-do]');
    if (control) perform(()=>handleClick(control.dataset.do,control.dataset.i));
});
document.addEventListener('submit', event => {
    event.preventDefault();
    perform(()=>submit(event.target));
});
window.addEventListener('beforeunload',event=>{
    if (dirty) { event.preventDefault(); event.returnValue = ''; }
});
login();
