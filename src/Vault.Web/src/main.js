import './style.css';
import { request, isSealed, secrets, history, historyPage, name, json, secretData, version } from './api.js';
import { input, textarea, pretty } from './ui.js';
import { shell, welcome, system, secretsView, accessView, audit, dialog } from './views.js';

const app = document.querySelector('#app');
const defaultAuditFilters = () => ({subject:'', method:'', path:'', statusCode:'', from:'', to:'', limit:50});
const defaultRights = () => ({administrator:false, auditRead:false, capabilities:[], createBelow:false});
const capabilities = (key, directory, options) => {
  const path = `kv${key ? `/${key}` : ''}`;
  return api(`/sys/capabilities?${new URLSearchParams({path, directory})}`, 'GET', undefined, options);
};
const state = { page: 'secrets', status: null, token: '', rights:defaultRights(), folder: '', secret: null, keys: [], versions: [], latestVersion:null, historyBefore:null, historyNext:null, revealed: null, names: [], record: null, events: [], auditFilters:defaultAuditFilters(), auditPages:[''], auditNext:null, auditThrough:null, loadError: '', modal: null };
let pending = false;
let notice = '';
let opener;

const api = async (path, method, body, options) => (await request(path, { token: state.token, method, body, ...options })).data;
const accessPath = (key = state.record?.name) => {
  const base = state.page === 'approles' ? '/auth/approle/roles' : `/sys/${state.page}`;
  return key === undefined ? base : `${base}/${name(key)}`;
};
const available = () => state.status?.initialized && !state.status.sealed;
const secretField = (key, label) => input(key, label, {type:'password', attrs:'autocomplete="off"'});
const take = (data, key) => String(data.get(key) ?? '').trim();
const confirm = (title, description, execute, label = 'Подтвердить', danger = true) => open({title, description, execute, label, danger});

function render() {
  const active = state.page === 'system' ? system : !available() || !state.token ? welcome : state.page === 'secrets' ? secretsView : state.page === 'audit' ? audit : accessView;
  app.innerHTML = shell(state, active(state)) + (state.modal ? dialog(state.modal) : '');
  if (state.modal) {
    document.querySelector('#modal').showModal();
    document.querySelector('#modal-title').focus();
  }
  if (notice) message(notice);
}

function message(text, error = false, inModal = false) {
  const box = document.querySelector(inModal ? '#dialog-notice' : '#notice');
  if (!box) return;
  box.textContent = text;
  box.classList.toggle('error', error);
  box.hidden = !text;
}

function open(modal) {
  const active = document.activeElement;
  if (active?.dataset.action) opener = [active.dataset.action, active.dataset.value];
  state.modal = modal;
}

function close() {
  state.modal = null;
  render();
  const target = Array.from(app.querySelectorAll('[data-action]')).find(el => el.dataset.action === opener?.[0] && el.dataset.value === opener?.[1]);
  target?.focus();
  opener = undefined;
}

function issued(data, description, operation) {
  state.modal = {title: operation === 'shares' ? 'Доли ключа' : `Токен: ${data.name}`, description, operation, sensitive: operation === 'shares' ? data.unsealShares : [data.token]};
}

function clearPage() {
  state.rights = defaultRights();
  Object.assign(state, {folder:'', secret:null, keys:[], versions:[], latestVersion:null, historyBefore:null, historyNext:null, revealed:null, names:[], record:null, events:[], auditFilters:defaultAuditFilters(), auditPages:[''], auditNext:null, auditThrough:null, loadError:''});
}

async function status() {
  try {
    const result = await api('/sys/seal-status', 'GET', undefined, {token:''});
    if (typeof result?.initialized !== 'boolean' || typeof result.sealed !== 'boolean') throw new Error('API вернул некорректный статус Vault.');
    state.status = result;
  } catch (error) {
    state.status = null;
    clearPage();
    throw error;
  }
  if (!available()) clearPage();
}

async function load(initialRights) {
  state.loadError = '';
  if (!available() || !state.token) return;
  state.revealed = null;
  try {
    state.rights = defaultRights();
    state.rights = initialRights ?? await capabilities(state.secret ?? state.folder, !state.secret);
    if (state.page === 'system') return;
    if (state.page === 'secrets') {
      if (state.secret) {
        Object.assign(state, {versions:[], latestVersion:null, historyBefore:null, historyNext:null});
        if (state.rights.capabilities.includes('read')) {
          try { await loadHistory(); }
          catch (error) { if (error.status !== 404) throw error; }
        }
      } else state.keys = (await api(`${secrets(state.folder)}?browse=true`)).keys;
    } else if (state.page === 'audit') {
      state.events = [];
      state.auditNext = null;
      const params = new URLSearchParams(Object.entries(state.auditFilters).filter(([, value]) => value !== ''));
      for (const key of ['from', 'to']) if (params.has(key)) params.set(key, new Date(params.get(key)).toISOString());
      const before = state.auditPages.at(-1);
      if (before) params.set('before', before);
      if (state.auditThrough) params.set('through', state.auditThrough);
      const result = await api(`/sys/audit?${params}`);
      state.events = result.events;
      state.auditNext = result.nextBefore;
      state.auditThrough = result.through;
    } else {
      state.names = (await api(accessPath(undefined))).names;
    }
  } catch (error) {
    if (error.status === 401 || isSealed(error)) throw error;
    state.loadError = error.message;
  }
}

async function loadHistory(before = null) {
  const result = await api(historyPage(state.secret, before), 'GET', undefined, {lossless:true});
  state.versions = result.versions;
  state.historyBefore = before;
  state.historyNext = result.nextBefore;
  if (!before) state.latestVersion = state.versions[0] ?? null;
  state.revealed = null;
}

async function page(key) {
  clearPage();
  state.page = key;
  await load();
}

async function folder(key) {
  Object.assign(state, {folder:key, secret:null, revealed:null, keys:[]});
  await load();
}

async function openSecret(key) {
  if (!key) throw new Error('Укажите путь секрета.');
  secrets(key);
  Object.assign(state, {secret:key, folder:key.split('/').slice(0, -1).join('/'), revealed:null, versions:[]});
  await load();
}

async function readSecret(v) {
  const query = v ? `?version=${version(v)}` : '';
  state.revealed = await api(`${secrets(state.secret)}${query}`, 'GET', undefined, {lossless:true});
}

function secretEditor(create, fixedPath = false) {
  const fromCard = !create || fixedPath;
  const latest = state.latestVersion;
  const expected = fromCard ? latest?.version ?? (state.rights.capabilities.includes('read') && !state.loadError ? 0 : '') : '';
  open({title: !fromCard ? 'Создать секрет' : create && !latest ? 'Создать секрет по этому пути' : 'Записать новую версию',
    description: !fromCard ? 'Укажите путь внутри движка kv и данные в формате JSON.' : `Новые данные будут записаны по пути ${state.secret}. История сохранится.`,
    fields: (!fromCard ? input('path', 'Путь', {value: state.folder ? `${state.folder}/` : '', placeholder: 'team/service'}) : '') + textarea('data', 'Данные JSON', '{}') + input('cas', 'Ожидаемая версия (CAS)', {value:expected, optional:true, attrs:'inputmode="numeric"', hint:'0 требует отсутствия истории. Пустое поле отключает проверку изменений.'}),
    label: !fromCard ? 'Создать' : 'Записать', async execute(data) {
      const key = fromCard ? state.secret : take(data, 'path');
      if (!key) throw new Error('Укажите путь секрета.');
      const cas = take(data, 'cas');
      const value = secretData(take(data, 'data'));
      const result = await request(secrets(key), {token:state.token, method:create ? 'POST' : 'PUT', lossless:true, body:{data:value, ...(cas && {cas:version(cas, true)})}});
      notice = result.version ? `Версия ${result.version} записана.` : 'Секрет записан.';
      // Keep a write-only user's current folder usable when history is forbidden.
      if (fromCard) await load();
      else await folder(state.folder);
    },
  });
}

function versionAction(action, value) {
  const v = version(value);
  const options = {
    'delete-version': ['Удалить версию', 'Версия исчезнет из списка доступных. Её можно будет восстановить.', `${secrets(state.secret)}?version=${v}`, 'DELETE'],
    'restore-version': ['Восстановить версию', 'Удалённая версия снова станет доступной для чтения.', history(state.secret, v), 'POST'],
    'destroy-version': ['Уничтожить версию', 'Шифротекст будет уничтожен. Это действие нельзя отменить.', history(state.secret, v), 'DELETE'],
  };
  const [title, description, path, method] = options[action];
  confirm(`${title} ${v}?`, description, async () => {
    await api(path, method);
    state.revealed = null;
    notice = 'Состояние версии обновлено.';
    await load();
  }, title, action !== 'restore-version');
}

async function record(key) { state.record = await api(accessPath(key)); }

function recordEditor(create) {
  const current = state.record;
  const type = state.page;
  const labels = {users:['пользователя','имя пользователя'], roles:['роль','имя роли'], policies:['политику','имя политики']};
  const [label, field] = labels[type];
  let fields = create ? input('name', `Имя (${field})`) : '';
  if (type === 'policies') fields += textarea('rules', 'Правила JSON', pretty(current?.rules ?? [{path:'kv/team/*', capabilities:['list', 'read']}]), 'Операции: list, create, read, update, delete.');
  if (!create && type === 'roles') fields += input('description', 'Описание', {value:current.description, optional:true});
  if (!create && type === 'users') fields += `${current.administrator ? '' : `<label class="check"><input type="checkbox" name="enabled" ${current.enabled ? 'checked' : ''}> Доступ разрешён</label>`}${textarea('metadata', 'Метаданные JSON', pretty(current.metadata), 'Значения должны быть строками. Пустой объект очищает метаданные.')}`;
  open({title:`${create ? 'Создать' : 'Изменить'} ${label}`, description: type === 'policies' ? 'Правила определяют доступ к путям Vault.' : 'Изменения применяются сразу.', fields, async execute(data) {
    const key = create ? take(data, 'name') : current.name;
    const path = accessPath(key);
    if (type === 'policies') {
      const rules = json(take(data, 'rules'));
      if (!Array.isArray(rules) || !rules.every(rule => rule && typeof rule.path === 'string' && Array.isArray(rule.capabilities) && rule.capabilities.length && rule.capabilities.every(capability => ['list','create','read','update','delete'].includes(capability)))) throw new Error('Ожидается массив правил с путями и допустимыми операциями.');
      await api(path, 'PUT', {rules});
    } else if (create) {
      const result = await api(path, 'POST');
      if (type === 'users') issued(result, 'Сохраните токен в надёжном месте. Он больше не будет показан.');
    } else if (type === 'roles') await api(path, 'PATCH', {description:take(data, 'description')});
    else {
      const metadata = json(take(data, 'metadata'));
      if (!metadata || Array.isArray(metadata) || typeof metadata !== 'object' || Object.values(metadata).some(value => typeof value !== 'string')) throw new Error('Метаданные должны быть объектом со строковыми значениями.');
      await api(path, 'PATCH', {enabled:current.administrator ? null : data.has('enabled'), metadata});
    }
    notice = 'Изменения сохранены.';
    // Do not risk losing a one-time token by making another request before showing it.
    if (state.modal?.sensitive) { state.names = [...new Set([...state.names, key])].sort(); }
    else await record(key);
  }});
}

function bindingPath(type, args) {
  const [a, b, c] = args.map(name);
  return type === 'policy' ? `/sys/roles/${a}/policies/${b}` : `/sys/subjects/${a}/${b}/roles/${c}`;
}

function bind(type) {
  const key = state.record.name;
  const policy = type === 'policy';
  const askForRole = state.page !== 'roles';
  const askForSubject = !policy && !askForRole;
  const subjectType = askForSubject
    ? '<label class="field"><span>Тип субъекта</span><select name="subjectType" required><option value="user">Пользователь</option><option value="approle">AppRole</option></select></label>'
    : '';
  open({title: policy ? 'Привязать политику' : 'Назначить роль', description:'Укажите имя существующей записи.',
    fields: subjectType + input('name', askForRole ? 'Имя роли' : policy ? 'Имя политики' : 'Имя субъекта'), async execute(data) {
      const value = take(data, 'name');
      const args = policy ? (askForRole ? [value, key] : [key, value])
        : askForSubject ? [take(data, 'subjectType'), value, key] : [state.page === 'approles' ? 'approle' : 'user', key, value];
      await api(bindingPath(type, args), 'PUT');
      notice = 'Привязка добавлена.';
      await record(key);
    },
  });
}

async function signIn(token) {
  let rights;
  try { rights = await capabilities('', true, {token}); }
  catch (error) {
    if (error.status === 401) throw new Error('Vault отклонил токен. Нужен действующий токен доступа, а не bootstrap-токен или доля ключа. Если токен администратора утерян, нажмите «Восстановить токен».');
    throw error;
  }
  state.token = token;
  await load(rights);
}

async function changePassword(method, body) {
  const username = state.record.name;
  await api(`/auth/userpass/users/${name(username)}/password`, method, body);
  notice = method === 'DELETE' ? 'Пароль удалён.' : 'Пароль сохранён.';
  await record(username);
}

function createAppRole() {
  open({
    title:'Создать AppRole', label:'Создать',
    fields:input('name', 'Имя AppRole') + input('tokenTtlSeconds', 'Срок сессии, с', {
      type:'number', value:900, attrs:'min="1" max="3600"', hint:'От 1 до 3600 секунд'
    }),
    async execute(data) {
      const result = await api(accessPath(take(data, 'name')), 'POST', {tokenTtlSeconds:Number(data.get('tokenTtlSeconds'))});
      state.record = {...result, roles:[], secretIds:[]};
      notice = 'AppRole создана. Назначьте роли доступа и выпустите SecretID.';
    }
  });
}

function toggleAppRole() {
  const enabled = !state.record.enabled;
  const label = enabled ? 'Включить' : 'Отключить';
  const description = enabled ? 'Действующие SecretID снова можно будет использовать.' :
    'Вход будет запрещён, а все сессии этой AppRole будут отозваны. SecretID сохранят свои сроки и лимиты.';
  confirm(`${label} AppRole ${state.record.name}?`, description, async () => {
    await api(accessPath(), 'PATCH', {enabled});
    state.record.enabled = enabled;
    notice = enabled ? 'AppRole включена.' : 'AppRole отключена.';
  }, label, !enabled);
}

function issueSecretId() {
  open({
    title:'Выпустить SecretID', label:'Выпустить',
    fields:input('ttlSeconds', 'Срок действия, с', {type:'number', value:3600, attrs:'min="1" max="86400"', hint:'От 1 до 86 400 секунд'}) +
      input('maxUses', 'Число входов', {type:'number', value:1, attrs:'min="1" max="1000"', hint:'От 1 до 1000'}),
    async execute(data) {
      const maxUses = Number(data.get('maxUses'));
      const {secretId, accessor, expiresAt} = await api(`${accessPath()}/secret-ids`, 'POST', {
        ttlSeconds:Number(data.get('ttlSeconds')), maxUses
      });
      state.record.secretIds.push({accessor, expiresAt, remainingUses:maxUses});
      state.modal = {
        title:`SecretID для ${state.record.name}`, sensitive:[secretId, accessor], labels:['SecretID', 'Accessor для отзыва'],
        description:'Сохраните SecretID сейчас. После закрытия окна будет доступен только идентификатор для отзыва.'
      };
    }
  });
}

function revokeSecretId(accessor) {
  confirm('Отозвать SecretID?', `Вход с SecretID для ${accessor} прекратится. Ранее выданные сессии продолжат действовать.`, async () => {
    await api(`${accessPath()}/secret-ids/${name(accessor)}`, 'DELETE');
    state.record.secretIds = state.record.secretIds.filter(id => id.accessor !== accessor);
    notice = 'SecretID отозван.';
  }, 'Отозвать');
}

const actions = {
  'toggle-approle': toggleAppRole, 'issue-secret-id': issueSecretId, 'revoke-secret-id': revokeSecretId,
  'login-approle': () => open({
    title:'Вход через AppRole', label:'Войти',
    description:'Каждый успешный вход расходует одно использование SecretID.',
    fields:secretField('roleId', 'RoleID') + secretField('secretId', 'SecretID'),
    async execute(data) {
      const body = {roleId:take(data, 'roleId'), secretId:take(data, 'secretId')};
      const {token} = await api('/auth/approle/login', 'POST', body, {token:''});
      await signIn(token);
    }
  }),
  userpass: () => open({
    title:'Вход по паролю', label:'Войти',
    fields:input('username', 'Имя пользователя') + secretField('password', 'Пароль'),
    async execute(data) {
      const body = {username:take(data, 'username'), password:data.get('password')};
      const { token } = await api('/auth/userpass/login', 'POST', body, {token:''});
      await signIn(token);
    }
  }),
  'set-password': () => open({
    title:state.record.hasPassword ? 'Сменить пароль' : 'Задать пароль',
    description:'От 15 до 256 символов. Сохранение завершит все сеансы входа по паролю.',
    fields:secretField('password', 'Новый пароль') + secretField('repeat', 'Повторите пароль'),
    label:'Сохранить', async execute(data) {
      const password = data.get('password');
      if (password !== data.get('repeat')) throw new Error('Пароли не совпадают.');
      if (Array.from(password).length < 15 || Array.from(password).length > 256 || !password.trim())
        throw new Error('Введите пароль длиной от 15 до 256 символов.');
      await changePassword('PUT', {password});
    }
  }),
  'delete-password': () => confirm('Удалить пароль?', 'Все сеансы входа по паролю завершатся.',
    () => changePassword('DELETE'), 'Удалить'),

  home: () => page('secrets'), page, logout: () => { state.token = ''; state.modal = null; notice = ''; return page('secrets'); },
  status: async () => { await status(); await load(); }, refresh: () => state.page !== 'secrets' && state.record ? record(state.record.name) : load(), folder,
  'audit-next': () => { if (state.auditNext) { state.auditPages.push(state.auditNext); return load(); } },
  'audit-prev': () => { if (state.auditPages.length > 1) { state.auditPages.pop(); return load(); } },
  'audit-reset': () => { state.auditFilters = defaultAuditFilters(); return reloadAudit(); },
  secret: openSecret, 'create-secret': () => secretEditor(true), 'recreate-secret': () => secretEditor(true, true),
  'update-secret': () => secretEditor(false),
  'open-folder': () => open({title:'Открыть каталог', description:'Путь указывается относительно движка kv.', fields:input('path', 'Путь каталога', {placeholder:'team'}), label:'Открыть', execute:data => { const key = take(data, 'path').replace(/\/$/, ''); secrets(key); return folder(key); }}),
  'open-secret': () => open({title:'Открыть секрет', description:'Путь указывается относительно движка kv.', fields:input('path', 'Путь секрета', {placeholder:'team/service'}), label:'Открыть', execute:data => openSecret(take(data, 'path'))}),
  'read-secret': () => open({title:'Прочитать секрет', description:'Оставьте номер пустым, чтобы прочитать последнюю версию.', fields:input('version', 'Версия', {optional:true, attrs:'inputmode="numeric"'}), label:'Прочитать', execute:data => readSecret(take(data, 'version'))}),
  'history-older': () => loadHistory(state.historyNext),
  'history-latest': () => loadHistory(),
  'read-version': readSecret, 'hide-secret': () => { state.revealed = null; },
  'manage-version': action => open({title:action === 'restore-version' ? 'Восстановить версию' : 'Удалить версию', description:'Укажите номер версии. Изменение применяется сразу.', fields:input('version', 'Версия', {attrs:'inputmode="numeric"'}), danger:action === 'delete-version', async execute(data) {
    const v = version(take(data, 'version'));
    if (action === 'restore-version') await api(history(state.secret, v), 'POST');
    else await api(`${secrets(state.secret)}?version=${v}`, 'DELETE');
    state.revealed = null;
    notice = 'Состояние версии обновлено.';
    await load();
  }}),
  'delete-version': v => versionAction('delete-version', v), 'restore-version': v => versionAction('restore-version', v), 'destroy-version': v => versionAction('destroy-version', v),
  record, 'create-record': () => state.page === 'approles' ? createAppRole() : recordEditor(true), 'edit-record': () => recordEditor(false), bind,
  unbind: value => confirm('Удалить привязку?', 'Права доступа изменятся сразу.', async () => { const [type, ...args] = JSON.parse(value); await api(bindingPath(type, args), 'DELETE'); notice = 'Привязка удалена.'; await record(state.record.name); }, 'Отвязать'),
  'delete-record': () => confirm(`Удалить ${state.record.name}?`, 'Запись и все её привязки будут удалены.', async () => { await api(accessPath(), 'DELETE'); notice = 'Запись удалена.'; await page(state.page); }, 'Удалить'),
  revoke: () => confirm('Отозвать токен?', 'Текущий токен сразу потеряет силу.', async () => { await api(`${accessPath()}/token/revoke`, 'POST'); notice = 'Токен отозван.'; await record(state.record.name); }, 'Отозвать'),
  rotate: () => confirm('Выпустить новый токен?', 'Текущий токен сразу потеряет силу. Новый токен будет показан только один раз.', async () => {
    const result = await api(`${accessPath()}/token/rotate`, 'POST');
    if (result.name === 'admin') state.token = result.token;
    state.record.hasToken = true;
    issued(result, 'Сохраните новый токен в надёжном месте. Старый токен отозван.');
  }, 'Выпустить', false),
  init: () => open({title:'Инициализация Vault', description:'Доли выдаются только один раз. Сохраните их раздельно.', fields: secretField('token', 'Токен инициализации') + input('shares', 'Число долей', {type:'number', value:5, attrs:'min="1" max="255"'}) + input('threshold', 'Порог распечатывания', {type:'number', value:3, attrs:'min="1" max="255"'}), label:'Инициализировать', async execute(data) {
    const shares = Number(take(data, 'shares'));
    const threshold = Number(take(data, 'threshold'));
    if (threshold > shares) throw new Error('Порог не может превышать число долей.');
    const result = await api('/sys/init', 'POST', {shares, threshold}, {token:'', headers:{'X-Vault-Bootstrap-Token':take(data, 'token')}});
    state.status = {initialized:true, sealed:true, shares, threshold, progress:0};
    issued(result, 'Сохраните доли раздельно. Без кворума открыть хранилище невозможно.', 'shares');
  }}),
  unseal: () => open({title:'Распечатать Vault', description:`Внесено долей: ${state.status.progress} из ${state.status.threshold}. Вводите по одной доле за раз.`, fields:secretField('share', 'Доля ключа'), label:'Внести долю', async execute(data) {
    try { state.status = await api('/sys/unseal', 'POST', {share:take(data, 'share')}, {token:''}); }
    catch (error) {
      // A rejected quorum can reset server-side progress.
      await status().catch(() => {});
      state.modal.description = state.status ? `Внесено долей: ${state.status.progress} из ${state.status.threshold}. Вводите по одной доле за раз.` : 'Не удалось проверить прогресс распечатывания.';
      document.querySelector('#dialog-description').textContent = state.modal.description;
      throw error;
    }
    notice = state.status.sealed ? `Внесено долей: ${state.status.progress} из ${state.status.threshold}.` : 'Хранилище распечатано.';
    await load();
  }}),
  bootstrap: () => open({title:'Создать администратора', description:'Введите отдельный токен первичной настройки администратора из терминала сервера или закрытого bootstrap-файла.', fields:secretField('token', 'Bootstrap-токен администратора'), label:'Создать', async execute(data) {
    const result = await api('/sys/bootstrap-admin', 'POST', undefined, {token:'', headers:{'X-Vault-Admin-Bootstrap-Token':take(data, 'token')}});
    issued(result, 'Сохраните токен и используйте его для входа. Он больше не будет показан.');
  }}),
  recover: () => open({title:'Восстановить токен администратора', description:`Нужно разных долей: ${state.status.threshold}. Старый токен будет отозван сразу.`, fields:Array.from({length:Number(state.status.threshold)}, (_, i) => secretField(`share-${i}`, `Доля ${i + 1}`)).join(''), label:'Выпустить токен', async execute(data) {
    const shares = Array.from(data.values(), value => value.trim());
    if (shares.some(share => !share) || new Set(shares).size !== shares.length) throw new Error('Введите разные непустые доли.');
    const result = await api('/sys/generate-root', 'POST', {shares}, {token:''});
    state.token = '';
    clearPage();
    issued(result, 'Сохраните новый токен и используйте его для входа. Он больше не будет показан.');
  }}),
  seal: () => confirm('Запечатать Vault?', 'Секреты будут недоступны до повторного распечатывания.', async () => {
    await api('/sys/seal', 'POST');
    state.status = {...state.status, sealed:true, progress:0};
    state.token = '';
    clearPage();
    notice = 'Хранилище запечатано.';
  }, 'Запечатать'), close,
};

async function run(execute, { modal = false } = {}) {
  if (pending) return;
  pending = true;
  const form = state.modal;
  notice = '';
  message('');
  message('', false, modal);
  app.setAttribute('aria-busy', 'true');
  try {
    await execute();
    if (modal && state.modal === form) close();
    else render();
  } catch (error) {
    if (error.status === 401 && state.token) {
      state.token = '';
      clearPage();
      state.modal = null;
      render();
    } else if (isSealed(error)) {
      state.revealed = null;
      await status().catch(() => {});
      if (!available()) state.modal = null;
      render();
    } else if (!state.modal && !modal) render();
    const detail = error.type === 'urn:vault-api:problem:invalid-approle-credentials'
      ? 'Вход отклонён. Проверьте RoleID, SecretID и состояние AppRole.' : error.message;
    message(detail, true, Boolean(state.modal));
  } finally {
    pending = false;
    app.removeAttribute('aria-busy');
  }
}

app.addEventListener('click', event => {
  const el = event.target.closest('button[data-action]');
  if (!el || pending) return;
  if (el.dataset.action === 'close') { close(); return; }
  if (el.dataset.action === 'audit-preset') {
    const form = el.closest('form');
    const now = new Date();
    const start = new Date(now);
    const end = new Date(Math.floor(now.getTime() / 1000) * 1000 + 1000);
    if (el.dataset.value === 'today') {
      start.setHours(0, 0, 0, 0);
      end.setTime(start.getTime());
      end.setDate(end.getDate() + 1);
    } else start.setTime(end.getTime() - Number(el.dataset.value) * 3600000);
    const local = date => new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 19);
    form.elements.from.value = local(start);
    form.elements.to.value = local(end);
    form.requestSubmit();
    return;
  }
  run(() => actions[el.dataset.action](el.dataset.value));
});
app.addEventListener('cancel', event => {
  if (event.target.id !== 'modal') return;
  event.preventDefault();
  if (!pending) close();
}, true);
function reloadAudit() {
  state.auditPages = [''];
  state.auditThrough = null;
  return load();
}

app.addEventListener('submit', event => {
  const { target: form } = event;
  if (!form.dataset.form) return;
  event.preventDefault();
  if (pending) return;
  const data = new FormData(form);
  form.querySelectorAll('input[type=password]').forEach(element => { element.value = ''; });
  switch (form.dataset.form) {
    case 'modal': run(() => state.modal.execute(data), {modal:true}); break;
    case 'audit': run(async () => {
      const filters = Object.fromEntries(Object.keys(defaultAuditFilters()).map(key => [key, take(data, key)]));
      if (filters.from && filters.to && new Date(filters.from) >= new Date(filters.to)) {
        message('Начало периода должно быть раньше конца.', true);
        return;
      }
      state.auditFilters = filters;
      await reloadAudit();
    }); break;
    case 'login': run(async () => {
      const token = take(data, 'token').replace(/^Bearer\s+/i, '');
      if (!token) throw new Error('Введите токен доступа.');
      if (!/^[!-~]+$/.test(token)) throw new Error('Токен должен быть одной строкой без пробелов. Скопируйте только значение токена.');
      await signIn(token);
    }); break;
  }
});
app.addEventListener('input', event => {
  if (!event.target.matches('[data-filter]')) return;
  const value = event.target.value.toLowerCase();
  let found = false;
  app.querySelectorAll('[data-item]').forEach(row => {
    row.hidden = !row.dataset.item.toLowerCase().includes(value);
    found ||= !row.hidden;
  });
  const empty = app.querySelector('.no-results');
  if (empty) empty.hidden = found;
});

render();
run(status);
