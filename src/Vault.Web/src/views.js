import { prettySecret } from './api.js';
import { badge, button as b, code, date, empty, esc, icon, input, pretty, table, textarea } from './ui.js';

export const pages = {
  secrets: ['Секреты', 'key'], users: ['Пользователи', 'users'], approles: ['AppRole', 'key'], roles: ['Роли', 'shield'],
  policies: ['Политики', 'file'], audit: ['Аудит', 'audit'], system: ['Система', 'lock'],
};
const primary = (label, action, value) => b(label, action, { style: 'primary', glyph: 'plus', value });
const title = (section, heading, description, actions = '') => `<div class="crumb">Консоль ${icon('chevron')} ${esc(section)}</div><header class="page-heading"><div><h1>${esc(heading)}</h1><p>${esc(description)}</p></div><div class="actions">${actions}</div></header>`;
const panel = (heading, description, body, actions = '', glyph = '') => `<section class="panel"><header class="panel-head">${glyph ? `<span class="tile">${icon(glyph)}</span>` : ''}<div><h2>${esc(heading)}</h2>${description ? `<p>${esc(description)}</p>` : ''}</div><div class="actions">${actions}</div></header>${body}</section>`;
const filter = label => `<label class="filter">${icon('search')}<input type="search" placeholder="${esc(label)}" aria-label="${esc(label)}" data-filter autocomplete="off"></label>`;
const row = (label, glyph, action, value, prefix = '') => `<li data-item="${esc(label)}"><button type="button" class="list-row" data-action="${action}" data-value="${esc(value)}"><span class="row-icon">${icon(glyph)}</span><code>${esc(label)}</code><span class="row-aside">${prefix}${icon('chevron')}</span></button></li>`;
const list = (rows, glyph, label, description) => rows.length ? `<ul class="rows">${rows.join('')}</ul><p class="no-results" hidden>Нет совпадений.</p>` : empty(glyph, label, description);
const chips = values => values.length ? `<div class="chips">${values.map(value => badge(value)).join('')}</div>` : '<span class="muted">Нет привязок</span>';
const contact = state => state.status ? (state.status.initialized ? (state.status.sealed ? ['Запечатано', 'warn'] : ['Распечатано', 'ok']) : ['Не инициализировано', 'warn']) : ['Нет соединения', ''];

export function shell(state, view) {
  const [status, tone] = contact(state);
  const nav = key => `<button type="button" data-action="page" data-value="${key}" ${state.page === key ? 'aria-current="page"' : ''}>${icon(pages[key][1])}${pages[key][0]}</button>`;
  return `<header class="top"><button class="brand" type="button" data-action="home"><span class="mark">${icon('vault')}</span>Vault<span class="brand-divider"></span><small>КОНСОЛЬ</small></button><div class="top-right">${badge(status, `status ${tone}`)}${state.token ? buttonSignOut() : ''}</div></header>
    <div class="layout"><aside class="sidebar"><div class="workspace"><span class="workspace-icon">${icon('shield')}</span><div><strong>Хранилище</strong><small>Локальный экземпляр</small></div></div><nav aria-label="Разделы консоли"><h2>Хранилище</h2>${nav('secrets')}${state.rights.administrator ? `<h2>Управление доступом</h2>${nav('users')}${nav('approles')}${nav('roles')}${nav('policies')}` : ''}<h2>Операции</h2>${state.rights.auditRead ? nav('audit') : ''}${nav('system')}</nav><div class="side-bottom"><span>API <code>/v1</code></span><span>Vault Console</span></div></aside>
    <main id="main"><div id="notice" role="status" class="notice" hidden></div>${view}<footer><span>VAULT CONSOLE</span><span>Локальное хранилище секретов</span></footer></main></div>`;
}
const buttonSignOut = () => `<button class="exit" type="button" data-action="logout" title="Выйти" aria-label="Выйти">${icon('exit')}<span>Выйти</span></button>`;

export function welcome(state) {
  const [status, tone] = contact(state);
  const description = !state.status ? 'Проверьте подключение к API, чтобы продолжить.' : !state.status.initialized ? 'Инициализируйте хранилище, чтобы получить доли ключа.' : state.status.sealed ? 'Предъявите необходимое число долей ключа, чтобы открыть хранилище.' : 'Используйте токен, пароль или AppRole.';
  const step = !state.status ? '' : !state.status.initialized ? b('Инициализировать', 'init', {style:'primary'}) : state.status.sealed ? b('Внести долю ключа', 'unseal', {style:'primary'}) : '';
  return `${title('Рабочее пространство', 'Хранилище секретов', 'Управляйте секретами, доступом и настройками Vault из одной консоли.', b('Обновить статус', 'status', {glyph:'refresh'}))}
    <div class="welcome-grid"><section class="welcome panel"><span class="tile hero-icon">${icon('lock')}</span><span class="eyebrow">РАБОЧЕЕ ПРОСТРАНСТВО</span><h2>${state.status?.initialized && !state.status.sealed ? 'Вход в Vault' : 'Подключение к Vault'}</h2><p>${description}</p>${state.status?.initialized && !state.status.sealed ? `<form data-form="login" autocomplete="off">${input('token', 'Токен доступа', {type:'password', placeholder:'Bearer-токен', attrs:'autocomplete="off"'})}<button class="btn primary" type="submit">Войти ${icon('chevron')}</button></form><div class="welcome-links">${b('Войти по паролю', 'userpass')}${b('Войти через AppRole', 'login-approle')}${b('Создать администратора', 'bootstrap', {style:'text'})}${b('Восстановить токен', 'recover', {style:'text'})}</div>` : `<div class="actions">${step}</div>`}</section>
    <section class="connection panel"><span class="eyebrow">ЭКЗЕМПЛЯР</span><h2>Состояние Vault</h2><dl><div><dt>API</dt><dd>${code('/v1')}</dd></div><div><dt>Хранилище</dt><dd>${badge(status, tone)}</dd></div>${state.status?.initialized ? `<div><dt>Доли ключа</dt><dd>${code(`${state.status.threshold} из ${state.status.shares}`)}</dd></div>${state.status.sealed ? `<div><dt>Внесено долей</dt><dd>${code(`${state.status.progress} / ${state.status.threshold}`)}</dd></div>` : ''}` : ''}</dl>${b('Открыть систему', 'page', {value:'system', glyph:'chevron'})}</section></div>`;
}

export function system(state) {
  const s = state.status;
  const [status, tone] = contact(state);
  return `${title('Операции', 'Система', 'Управляйте состоянием хранилища и ключами распечатывания.', b('Обновить статус', 'status', {glyph:'refresh'}))}
    <div class="stat-grid">${[['Состояние', badge(status, tone)], ['Доли ключа', esc(s?.initialized ? s.shares : '—')], ['Порог распечатывания', esc(s?.initialized ? s.threshold : '—')], ['Внесено долей', esc(s?.initialized && s.sealed ? `${s.progress} / ${s.threshold}` : '—')]].map(([label, value]) => `<div class="panel stat"><span>${label}</span><strong>${value}</strong></div>`).join('')}</div>
    ${panel('Операции хранилища', 'Инициализация, открытие и восстановление доступа.', `<div class="body actions">${!s ? b('Повторить подключение', 'status') : !s.initialized ? b('Инициализировать', 'init', {style:'primary'}) : s.sealed ? b('Внести долю ключа', 'unseal', {style:'primary'}) : !state.token ? [b('Создать администратора', 'bootstrap'), b('Восстановить токен администратора', 'recover'), b('Войти', 'home', {style:'primary'})].join('') : state.rights.administrator ? b('Запечатать Vault', 'seal', {style:'danger'}) + b('Восстановить токен администратора', 'recover') : '<span class="muted">Нет доступных системных операций.</span>'}</div>`, '', 'lock')}`;
}

export function secretsView(state) {
  const { folder, secret, keys } = state;
  if (secret) return secretView(state, secret);
  const segments = folder ? folder.split('/') : [];
  const trail = [b('kv', 'folder', {value:'', style:'text'}), ...segments.map((part, i) => b(part, 'folder', {value:segments.slice(0, i + 1).join('/'), style:'text'}))].join(icon('chevron'));
  return `${title('Хранилище', 'Секреты', 'Просматривайте секреты KV и управляйте их версиями.', b('Обновить', 'refresh', {glyph:'refresh'}) + (state.rights.createBelow ? primary('Создать секрет', 'create-secret') : ''))}
    ${panel('Движок KV', 'Версионируемое хранилище ключей и значений', `<div class="toolbar"><div class="trail">${trail}</div>${filter('Фильтр по имени')}</div>${state.loadError ? empty('lock', 'Список недоступен', state.loadError) : list(keys.map(k => row(k, k.endsWith('/') ? 'folder' : 'key', k.endsWith('/') ? 'folder' : 'secret', [folder, k.replace(/\/$/, '')].filter(Boolean).join('/'))), 'folder', 'Нет доступных секретов', 'Здесь появятся пути, которые разрешено просматривать по вашей политике доступа.')}`, b('Открыть каталог', 'open-folder') + b('Открыть секрет', 'open-secret'), 'key')}`;
}

function secretView(state, key) {
  const { rights, versions } = state;
  const can = action => rights.capabilities.includes(action);
  const read = can('read');
  const latest = state.latestVersion;
  const unavailable = latest && (latest.destroyedAt || latest.deletedAt)
    ? `<p class="body">${badge(latest.destroyedAt ? 'Последняя версия уничтожена' : 'Последняя версия удалена', 'warn')} Более ранние версии можно открыть из истории, если они доступны.</p>` : '';
  const rows = versions.map(v => {
    const available = !v.deletedAt && !v.destroyedAt;
    const option = action => ({value: String(v.version), style: action === 'destroy' ? 'danger' : ''});
    return [code(`v${v.version}`), badge(v.destroyedAt ? 'Уничтожена' : v.deletedAt ? 'Удалена' : 'Доступна', available ? 'ok' : 'warn'), esc(date(v.createdAt)), `<div class="actions">${available && read ? b('Прочитать', 'read-version', option()) : ''}${available && can('delete') ? b('Удалить', 'delete-version', option()) : ''}${v.deletedAt && !v.destroyedAt && can('update') ? b('Восстановить', 'restore-version', option()) : ''}${!v.destroyedAt && rights.administrator ? b('Уничтожить', 'destroy-version', option('destroy')) : ''}</div>`];
  });
  const historyNavigation = (state.historyBefore ? b('К последним версиям', 'history-latest') : '') +
    (state.historyNext ? b('Более ранние версии', 'history-older') : '');
  const manage = !read ? (can('update') ? b('Восстановить версию', 'manage-version', {value:'restore-version'}) : '') +
    (can('delete') ? b('Удалить версию', 'manage-version', {value:'delete-version', style:'danger'}) : '') : '';
  const known = read && !state.loadError;
  const active = latest && !latest.deletedAt && !latest.destroyedAt;
  const update = can('update') && (active || !known) ? primary('Новая версия', 'update-secret') : '';
  const create = can('create') && !active ? b(latest ? 'Записать новую версию' : 'Создать по этому пути', 'recreate-secret', {style:update ? '' : 'primary', glyph:'plus'}) : '';
  return `${title('Секреты', key, 'Управление данными и историей секрета.', b('К списку', 'folder', {value:state.folder}) + update + create)}
    ${read && state.revealed ? panel(`Значение · v${state.revealed.metadata?.version ?? '—'}`, 'Значение видно, пока открыта эта карточка.', `<pre class="payload">${esc(prettySecret(state.revealed.data))}</pre>`, b('Скрыть', 'hide-secret')) : ''}
    ${panel('История версий', 'Удалённые версии можно восстановить. Уничтоженные — нет.', state.loadError ? empty('lock', 'История недоступна', state.loadError) : rows.length ? unavailable + table(['Версия', 'Состояние', 'Создана', 'Действия'], rows) : read ? empty('file', 'Нет версий') : empty('lock', 'Чтение недоступно'), historyNavigation + (read ? b('Прочитать версию', 'read-secret', {glyph:'eye'}) : manage) + b('Обновить', 'refresh', {glyph:'refresh'}), 'file')}`;
}

function userGrants(user) {
  const status = !user.enabled ? 'Пользователь заблокирован: правила не дают доступа, пока он отключён.' :
    !user.hasToken ? 'У пользователя нет действующего токена, выданного администратором.' : '';
  const prefix = status ? `<p class="body">${esc(status)}</p>` : '';
  const explanation = user.administrator ? '<p class="body">Встроенный администратор имеет полный доступ независимо от ролей.</p>' :
    user.grants?.length ? table(['Роль', 'Политика', 'Путь', 'Действия'], user.grants.map(grant =>
      [code(grant.role), code(grant.policy), code(grant.path), chips(grant.capabilities)])) : empty('shield', 'Нет разрешающих правил');
  return panel('Эффективные права', 'Разрешения складываются по всем назначенным ролям. * относится только к движкам секретов; аудит требует точного правила sys/audit.', prefix + explanation, b('Обновить', 'refresh', {glyph:'refresh'}), 'shield');
}

function appRoleDetails(role) {
  const status = badge(role.enabled ? 'Включена' : 'Отключена', role.enabled ? 'ok' : 'warn');
  const toggle = b(role.enabled ? 'Отключить' : 'Включить', 'toggle-approle', {style:role.enabled ? 'danger' : ''});
  const summary = panel('Параметры входа', '', `<div class="body">
    <div class="chips">${status}${badge(`Сессия на ${role.tokenTtlSeconds} с`)}</div>
    ${textarea('roleId', 'RoleID', role.roleId, '', true)}</div>`, toggle);
  const credentials = role.secretIds.length
    ? table(['Accessor', 'Действует до', 'Осталось входов', ''], role.secretIds.map(id => [
        code(id.accessor), esc(date(id.expiresAt)), code(id.remainingUses),
        b('Отозвать', 'revoke-secret-id', {value:id.accessor, style:'danger'})
      ]))
    : empty('key', 'Нет действующих SecretID');
  const issue = role.enabled ? primary('Выпустить SecretID', 'issue-secret-id') : '';
  return summary + panel('SecretID', role.enabled ? 'Для входа нужны RoleID и SecretID.' :
    'Вход отключён. После включения можно использовать оставшиеся SecretID.', credentials, issue);
}

const accessInfo = {
  approles: ['AppRole', 'Настройте вход приложений и назначьте им роли доступа.', 'Создать AppRole'],
  users: ['Пользователи', 'Управляйте пользователями, ролями, паролями и токенами доступа.', 'Создать пользователя'],
  roles: ['Роли', 'Связывайте политики доступа с пользователями и AppRole.', 'Создать роль'],
  policies: ['Политики', 'Задавайте операции, разрешённые на конкретных путях.', 'Создать политику'],
};
export function accessView(state) {
  const page = state.page;
  const [label, description, create] = accessInfo[page];
  if (!state.record) return `${title('Управление доступом', label, description, b('Обновить', 'refresh', {glyph:'refresh'}) + primary(create, 'create-record'))}${panel(label, 'Для управления необходим токен администратора.', `<div class="toolbar">${filter('Фильтр по имени')}</div>${state.loadError ? empty('lock', 'Список недоступен', state.loadError) : list(state.names.map(n => row(n, pages[page][1], 'record', n)), pages[page][1], 'Список пуст')}`, '', pages[page][1])}`;
  const r = state.record;
  const binding = (heading, items, relation) => panel(heading, '', `<div class="body">${items.length ? `<ul class="bindings">${items.map(item => `<li>${code(item.label)}${b('Отвязать', 'unbind', {value:JSON.stringify([relation, ...item.args]), style:'danger'})}</li>`).join('')}</ul>` : '<span class="muted">Нет привязок</span>'}</div>`, primary('Добавить', 'bind', relation));
  if (page === 'approles') {
    const actions = b('К списку', 'page', {value:page}) + b('Обновить', 'refresh', {glyph:'refresh'});
    const roles = r.roles.map(role => ({label:role, args:['approle', r.name, role]}));
    return `${title(label, r.name, description, actions)}<div class="stack">${appRoleDetails(r)}${binding('Назначенные роли', roles, 'subject')}</div>`;
  }
  let details;
  if (page === 'users') {
    const passwordActions = r.administrator ? '' : b(r.hasPassword ? 'Сменить пароль' : 'Задать пароль', 'set-password') +
      (r.hasPassword ? b('Удалить пароль', 'delete-password', {style:'danger'}) : '');
    details = panel('Сведения', '', `<div class="body"><div class="chips">${badge(r.enabled ? 'Активен' : 'Заблокирован', r.enabled ? 'ok' : 'warn')}${badge(r.hasToken ? 'Токен выдан' : 'Токен не выдан')}${r.administrator ? badge('Администратор') : ''}</div><h3>Метаданные</h3><pre>${esc(pretty(r.metadata))}</pre></div>`, passwordActions + b('Ротация токена', 'rotate') + (r.administrator || !r.hasToken ? '' : b('Отозвать токен', 'revoke', {style:'danger'}))) + binding('Назначенные роли', r.roles.map(role => ({label:role, args:['user', r.name, role]})), 'subject') + userGrants(r);
  } else if (page === 'roles') {
    details = panel('Описание', '', `<div class="body">${esc(r.description || 'Описание не задано.')}</div>`) + binding('Привязанные политики', r.policies.map(policy => ({label:policy, args:[r.name, policy]})), 'policy') + binding('Субъекты', r.subjects.map(s => ({label:`${s.type}/${s.name}`, args:[s.type, s.name, r.name]})), 'subject');
  } else {
    details = panel('Правила доступа', '', r.rules.length ? table(['Путь', 'Разрешённые операции'], r.rules.map(rule => [code(rule.path), chips(rule.capabilities)])) : empty('file', 'Нет правил')) + binding('Привязанные роли', r.roles.map(role => ({label:role, args:[role, r.name]})), 'policy');
  }
  return `${title(label, r.name, description, b('К списку', 'page', {value:page}) + b('Изменить', 'edit-record') + (r.administrator ? '' : b('Удалить', 'delete-record', {style:'danger'})))}<div class="stack">${details}</div>`;
}

export function audit(state) {
  const body = state.loadError ? empty('lock', 'Журнал недоступен', state.loadError) : state.events.length ? table(['Время', 'Субъект', 'Метод', 'Путь', 'HTTP', 'ID запроса'], state.events.map(event => [esc(date(event.time)), event.subjectName ? code(`${event.subjectType}/${event.subjectName}`) : '—', code(event.method), code(event.path), badge(event.statusCode, event.statusCode < 400 ? 'ok' : 'warn'), code(event.requestId)])) : empty('audit', 'События не найдены', 'Измените фильтры или сбросьте их.');
  const filters = state.auditFilters;
  const form = `<form class="toolbar audit-form" data-form="audit">
    ${input('subject', 'Субъект', {optional:true, value:filters.subject, placeholder:'user/alice или alice', attrs:'maxlength="129"'})}
    ${input('method', 'HTTP-метод', {optional:true, value:filters.method, placeholder:'GET', attrs:'maxlength="32"'})}
    ${input('path', 'Путь содержит', {optional:true, value:filters.path, placeholder:'/v1/secrets/kv', attrs:'maxlength="601"'})}
    ${input('statusCode', 'Код ответа', {optional:true, value:filters.statusCode, type:'number', placeholder:'403', attrs:'min="100" max="599" step="1"'})}
    ${input('from', 'С (местное время)', {optional:true, value:filters.from, type:'datetime-local', attrs:'step="1"'})}
    ${input('to', 'До (не включая)', {optional:true, value:filters.to, type:'datetime-local', attrs:'step="1"'})}
    ${input('limit', 'На странице', {value:filters.limit, type:'number', attrs:'min="1" max="500" step="1"'})}
    <div class="actions">${b('Последний час', 'audit-preset', {value:'1'})}${b('Сегодня', 'audit-preset', {value:'today'})}${b('7 дней', 'audit-preset', {value:'168'})}</div>
    <div class="actions"><button class="btn primary" type="submit">${icon('search')} Применить</button>${b('Сбросить', 'audit-reset')}</div>
  </form>`;
  const pagination = `<nav class="audit-pagination" aria-label="Страницы журнала"><span class="muted" aria-live="polite">Страница ${state.auditPages.length}</span><div class="actions">${b('Назад', 'audit-prev', {disabled:state.auditPages.length === 1})}${b('Далее', 'audit-next', {disabled:!state.auditNext})}</div></nav>`;
  return `${title('Операции', 'Аудит', 'Просматривайте недавние запросы к хранилищу.')}${panel('События журнала', 'Журнал не содержит значений секретов и токенов.', form + body + pagination, '', 'audit')}`;
}

export function dialog(modal) {
  const { title, description, fields, label, operation, sensitive, danger } = modal;
  return `<dialog id="modal" aria-labelledby="modal-title"><header class="dialog-head"><h2 id="modal-title" tabindex="-1">${esc(title)}</h2><button type="button" class="icon-btn" data-action="close" aria-label="Закрыть">${icon('close')}</button></header><div class="dialog-body"><p id="dialog-description">${esc(description)}</p><div id="dialog-notice" role="alert" class="notice" hidden></div>${sensitive ? `<div class="sensitive">${sensitive.map((value, i) => textarea(`output-${i}`, modal.labels?.[i] ?? (operation === 'shares' ? `Доля ${i + 1}` : 'Токен'), value, '', true)).join('')}</div><div class="actions dialog-actions">${b('Готово', 'close', {style:'primary'})}</div>` : `<form data-form="modal" autocomplete="off"><div class="fields">${fields ?? ''}</div><div class="actions dialog-actions">${b('Отмена', 'close')}<button type="submit" class="btn ${danger ? 'danger' : 'primary'}">${esc(label ?? 'Сохранить')}</button></div></form>`}</div></dialog>`;
}
