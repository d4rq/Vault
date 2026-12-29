// Клиент демо-страницы: обращается только к маршрутам /api/* этого же приложения.
// Все вызовы Vault.Sdk и запросы к PostgreSQL выполняются на сервере (см. VaultGateway.cs и DocumentStore.cs).

const $ = (selector) => document.querySelector(selector);
const esc = (value) => String(value ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const fmtDate = (value) => (value ? new Date(value).toLocaleString('ru-RU') : '—');
const fmtTime = (value) => (value ? new Date(value).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' }) : '');

const PROBLEM_TEXT = {
  'urn:vault-api:problem:cas-mismatch': 'Версия уже изменилась (cas-mismatch). Нажмите «Перечитать из Vault» и повторите запись.',
  'urn:vault-api:problem:secret-exists': 'Секрет уже существует (secret-exists). Для новой версии существующего секрета нужен UpdateAsync с CAS.',
  'urn:vault-api:problem:version-unavailable': 'Секрет или его последняя версия недоступна (version-unavailable).',
  'urn:vault-api:problem:capability-denied': 'У приложения нет права на эту операцию (capability-denied).',
  'urn:vault-api:problem:sealed': 'Хранилище запечатано (sealed): оператору нужно внести доли ключа.',
  'urn:vault-api:problem:invalid-approle-credentials': 'Vault отклонил RoleID или SecretID (invalid-approle-credentials).',
  'urn:vault-api:problem:invalid-bearer': 'Сессия недействительна (invalid-bearer). Проверьте VAULT_TOKEN или выпустите новый SecretID.',
  'database-unavailable': 'PostgreSQL недоступен. Проверьте, что база запущена, и параметры подключения в секрете Vault.',
  'database-auth-failed': 'PostgreSQL отклонил логин или пароль из секрета Vault (database-auth-failed).',
  'database-secret-invalid': 'Секрет подключения к БД заполнен не полностью (database-secret-invalid).',
  'database-error': 'PostgreSQL вернул ошибку (database-error).',
  'document-not-found': 'Документ не найден (document-not-found) — возможно, его уже удалили.',
  'invalid-request': 'Некорректные данные запроса (invalid-request).',
};

const state = { secretPath: 'kv/demo/database', documents: [], editingId: null };

function describe(problem) {
  if (!problem) return 'Не удалось выполнить запрос.';
  if (problem.problemType && PROBLEM_TEXT[problem.problemType]) return PROBLEM_TEXT[problem.problemType];
  return problem.detail || problem.problemType || 'Ошибка запроса.';
}

// Обёртка над fetch: не-2xx ответ приложения содержит { status, problemType, detail }.
async function call(method, url, body) {
  const response = await fetch(url, {
    method,
    cache: 'no-store',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  }).catch(() => {
    throw Object.assign(new Error('Демо-сервер недоступен.'), { problem: { problemType: 'demo-unreachable', detail: 'Демо-сервер не отвечает.' } });
  });
  const payload = await response.json().catch(() => null);
  if (!response.ok) {
    throw Object.assign(new Error(describe(payload)), { problem: payload, status: response.status });
  }
  return payload;
}

function notice(text, error = false) {
  const box = $('#notice');
  box.textContent = text;
  box.classList.toggle('error', error);
  box.hidden = !text;
}

function showBox(selector, text) {
  const box = $(selector);
  box.textContent = text;
  box.hidden = !text;
}

// --- Состояние Vault и сессия -------------------------------------------------

async function loadStatus() {
  try {
    const status = await call('GET', '/api/status');
    const vault = status.vault;
    const [label, tone] = !vault.initialized ? ['Не инициализировано', 'warn']
      : vault.sealed ? ['Запечатано', 'warn']
      : !vault.ready ? ['Не готово', 'warn']
      : ['Распечатано', 'ok'];
    const auth = status.auth.mode === 'approle'
      ? `AppRole · ${status.auth.subject}${status.auth.expiresAt ? ` · сессия до ${fmtTime(status.auth.expiresAt)}` : ''}`
      : status.auth.mode === 'token' ? 'Bearer-токен из VAULT_TOKEN' : 'Реквизиты не заданы';
    $('#status-badges').innerHTML =
      `<span class="badge ${tone}">Vault: ${esc(label)}</span>` +
      `<span class="badge ${status.auth.mode === 'none' ? 'warn' : ''}">${esc(auth)}</span>`;
    state.secretPath = status.secretPath;
    $('#db-secret-path').textContent = status.secretPath;
    document.querySelectorAll('code.path-ref').forEach((node) => { node.textContent = status.secretPath; });
  } catch (error) {
    $('#status-badges').innerHTML = '<span class="badge warn">Vault: нет связи</span>';
  }
}

// --- PostgreSQL: параметры подключения и проверка соединения -------------------

async function loadDatabase() {
  const badge = $('#database-badge');
  const body = $('#database-body');
  try {
    const db = await call('GET', '/api/database');
    state.database = db;
    if (db.connected) {
      badge.textContent = 'Подключение: есть';
      badge.className = 'badge ok';
    } else {
      badge.textContent = 'Подключение: ошибка';
      badge.className = 'badge warn';
    }
    const rows = [
      ['Секрет', `<code>${esc(db.path)}</code> · версия ${esc(db.secretVersion ?? '—')}`],
      ['Сервер', `${esc(db.host)}:${esc(db.port)}`],
      ['База', esc(db.database)],
      ['Пользователь', esc(db.username)],
      ['Пароль', db.passwordSet ? 'задан в секрете (не показывается)' : 'не задан'],
      ['SSL', esc(db.sslMode)],
    ];
    if (db.connected) rows.push(['PostgreSQL', esc(db.serverVersion)]);
    const error = !db.connected && db.errorDetail
      ? `<div class="inline-error spaced">${esc(db.errorDetail)}</div>`
      : '';
    body.innerHTML = `<div class="table-wrap"><table class="kv-table"><tbody>${rows.map(([label, value]) => `<tr><td class="row-label">${esc(label)}</td><td>${value}</td></tr>`).join('')}</tbody></table></div>${error}`;
  } catch (error) {
    badge.textContent = 'Недоступно';
    badge.className = 'badge warn';
    body.innerHTML = `<p class="muted">${esc(describe(error.problem))}</p>`;
  }
}

// --- Документы в PostgreSQL -----------------------------------------------------

function resetDocumentForm() {
  const form = $('#document-form');
  form.reset();
  form.elements.documentId.value = '';
  state.editingId = null;
  $('#document-submit').textContent = 'Создать документ';
  $('#document-cancel').hidden = true;
  $('#document-mode').textContent = 'Запись идёт в PostgreSQL через подключение, параметры которого прочитаны из Vault.';
}

function startEditDocument(id) {
  const document = state.documents.find((item) => item.id === id);
  if (!document) return;
  const form = $('#document-form');
  state.editingId = id;
  form.elements.documentId.value = String(document.id);
  form.elements.title.value = document.title;
  form.elements.content.value = document.content;
  $('#document-submit').textContent = 'Сохранить изменения';
  $('#document-cancel').hidden = false;
  $('#document-mode').textContent = `Редактирование документа #${document.id}. Обновление через PUT /api/documents/${document.id}.`;
  form.scrollIntoView({ behavior: 'smooth', block: 'center' });
}

async function loadDocuments() {
  const body = $('#documents-body');
  const count = $('#documents-count');
  showBox('#documents-error', '');
  try {
    const payload = await call('GET', '/api/documents');
    state.documents = payload.documents ?? [];
    count.textContent = `${state.documents.length} шт.`;
    count.className = 'badge ok';
    if (!state.documents.length) {
      body.innerHTML = '<p class="muted">Документов пока нет — создайте первый документ в форме выше.</p>';
      return;
    }
    const rows = state.documents.map((document) => `<tr>
        <td><code>#${esc(document.id)}</code></td>
        <td><strong>${esc(document.title)}</strong></td>
        <td class="doc-content" title="${esc(document.content)}">${esc(document.content || '—')}</td>
        <td>${esc(fmtDate(document.updatedAt))}</td>
        <td>
          <div class="doc-actions">
            <button class="btn small" type="button" data-action="edit" data-id="${esc(document.id)}">Изменить</button>
            <button class="btn small danger" type="button" data-action="delete" data-id="${esc(document.id)}">Удалить</button>
          </div>
        </td>
      </tr>`).join('');
    body.innerHTML = `<div class="table-wrap"><table>
        <thead><tr><th>ID</th><th>Заголовок</th><th>Содержимое</th><th>Обновлён</th><th></th></tr></thead>
        <tbody>${rows}</tbody></table></div>
      <p class="meta">Строки хранятся в таблице <code>documents</code> PostgreSQL. Каждый запрос читает секрет из Vault и подключается к базе с его логином и паролем.</p>`;
    body.querySelectorAll('button[data-action="edit"]').forEach((button) => {
      button.addEventListener('click', () => startEditDocument(Number(button.dataset.id)));
    });
    body.querySelectorAll('button[data-action="delete"]').forEach((button) => {
      button.addEventListener('click', () => deleteDocument(Number(button.dataset.id)));
    });
  } catch (error) {
    count.textContent = '—';
    count.className = 'badge warn';
    state.documents = [];
    body.innerHTML = '';
    showBox('#documents-error', describe(error.problem));
  }
}

async function deleteDocument(id) {
  if (!window.confirm(`Удалить документ #${id} из PostgreSQL?`)) return;
  try {
    await call('DELETE', `/api/documents/${id}`);
    notice(`Документ #${id} удалён из PostgreSQL.`);
    if (state.editingId === id) resetDocumentForm();
    await Promise.all([loadDocuments(), loadDatabase(), loadAudit()]);
  } catch (error) {
    showBox('#documents-error', describe(error.problem));
  }
}

$('#document-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const values = new FormData(form);
  const id = state.editingId;
  const body = {
    title: String(values.get('title') ?? ''),
    content: String(values.get('content') ?? ''),
  };
  const button = $('#document-submit');
  button.disabled = true;
  notice('');
  showBox('#documents-error', '');
  try {
    if (id) {
      await call('PUT', `/api/documents/${id}`, body);
      notice(`Документ #${id} обновлён в PostgreSQL (PUT /api/documents/${id}).`);
    } else {
      const result = await call('POST', '/api/documents', body);
      notice(`Документ #${result.document?.id} создан в PostgreSQL (POST /api/documents).`);
    }
    resetDocumentForm();
    await Promise.all([loadDocuments(), loadDatabase(), loadAudit()]);
  } catch (error) {
    showBox('#documents-error', describe(error.problem));
    await loadAudit();
  } finally {
    button.disabled = false;
  }
});

$('#document-cancel').addEventListener('click', () => {
  resetDocumentForm();
  showBox('#documents-error', '');
});

$('#documents-refresh').addEventListener('click', () => {
  notice('');
  Promise.all([loadDocuments(), loadDatabase()]);
});

$('#database-check').addEventListener('click', () => {
  notice('');
  loadDatabase();
});

// --- Секрет подключения к БД: чтение и запись с CAS -----------------------------

async function loadSecret() {
  showBox('#secret-error', '');
  const badge = $('#secret-version');
  try {
    const secret = await call('GET', '/api/secret');
    const form = $('#secret-form');
    form.elements.host.value = secret.data?.host ?? '';
    form.elements.port.value = secret.data?.port ?? '';
    form.elements.database.value = secret.data?.database ?? '';
    form.elements.username.value = secret.data?.username ?? '';
    form.elements.sslMode.value = secret.data?.sslMode ?? 'Disable';
    form.elements.password.value = '';
    form.elements.cas.value = secret.version ?? 0;
    badge.textContent = `Версия ${secret.version ?? '—'}`;
    badge.className = 'badge ok';
    $('#secret-meta').textContent = `Создана: ${fmtDate(secret.createdAt)} · пароль ${secret.data?.passwordSet ? 'задан' : 'не задан'} · данные получены через Kv.ReadAsync<DatabaseSecret>("${secret.path.replace('kv/', '')}")`;
  } catch (error) {
    badge.textContent = 'Недоступно';
    badge.className = 'badge warn';
    showBox('#secret-error', describe(error.problem));
  }
}

$('#secret-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const values = new FormData(form);
  const data = {
    host: String(values.get('host')).trim(),
    port: Number(values.get('port')),
    database: String(values.get('database')).trim(),
    username: String(values.get('username')).trim(),
    sslMode: String(values.get('sslMode')),
  };
  const password = String(values.get('password') ?? '');
  if (password) data.password = password;
  const body = { data, cas: Number(values.get('cas')) };

  const button = form.querySelector('button[type=submit]');
  button.disabled = true;
  notice('');
  try {
    const result = await call('POST', '/api/secret', body);
    notice(`Записана версия ${result.version}: POST /api/secret → Kv.${body.cas === 0 ? 'CreateAsync' : 'UpdateAsync'}(path, data, cas: ${body.cas})`);
    showBox('#secret-error', '');
    await Promise.all([loadSecret(), loadHistory(null), loadAudit(), loadDatabase(), loadDocuments()]);
  } catch (error) {
    showBox('#secret-error', describe(error.problem));
    if (error.problem?.problemType === 'urn:vault-api:problem:cas-mismatch') {
      notice('Запись отклонена: версия в Vault не совпала с ожидаемой.', true);
    }
    // Неудачный запрос тоже попадает в журнал аудита.
    await loadAudit();
  } finally {
    button.disabled = false;
  }
});

$('#reload').addEventListener('click', () => {
  notice('');
  refreshAll();
});

// --- История версий ------------------------------------------------------------

async function loadHistory(before = null) {
  const body = $('#history-body');
  const query = new URLSearchParams({ limit: '5' });
  if (before) query.set('before', before);
  try {
    const page = await call('GET', `/api/history?${query}`);
    if (!page.versions.length) {
      body.innerHTML = '<p class="muted">Версий пока нет: секрет ещё не записан.</p>';
      return;
    }
    const rows = page.versions.map((version) => {
      const [label, tone] = version.destroyedAt ? ['Уничтожена', 'warn']
        : version.deletedAt ? ['Удалена', 'warn']
        : ['Доступна', 'ok'];
      return `<tr><td><code>v${version.version}</code></td><td>${esc(fmtDate(version.createdAt))}</td><td><span class="badge ${tone}">${label}</span></td></tr>`;
    }).join('');
    body.innerHTML = `<div class="table-wrap"><table>
        <thead><tr><th>Версия</th><th>Создана</th><th>Состояние</th></tr></thead>
        <tbody>${rows}</tbody></table></div>
      <div class="pager">
        <span>${page.nextBefore ? 'Есть более ранние версии' : 'Показаны все версии'}</span>
        <div class="actions">
          ${before ? '<button class="btn" type="button" id="history-latest">К последним версиям</button>' : ''}
          ${page.nextBefore ? `<button class="btn" type="button" id="history-older" data-before="${esc(page.nextBefore)}">Более ранние версии</button>` : ''}
        </div>
      </div>`;
    $('#history-older')?.addEventListener('click', (e) => loadHistory(e.currentTarget.dataset.before));
    $('#history-latest')?.addEventListener('click', () => loadHistory(null));
  } catch (error) {
    body.innerHTML = `<p class="muted">${esc(describe(error.problem))}</p>`;
  }
}

// --- Права приложения ----------------------------------------------------------

async function loadCapabilities() {
  const body = $('#capabilities-body');
  try {
    const rights = await call('GET', '/api/capabilities');
    const chips = rights.capabilities.length
      ? rights.capabilities.map((capability) => `<span class="badge ok">${esc(capability)}</span>`).join('')
      : '<span class="muted">На этот путь прав нет</span>';
    body.innerHTML = `<div class="chips">
        ${chips}
        ${rights.auditRead ? '<span class="badge">читает аудит</span>' : ''}
        ${rights.administrator ? '<span class="badge">администратор</span>' : ''}
      </div>
      <p class="meta">Ответ Vault на запрос прав к <code class="path-ref">${esc(state.secretPath)}</code>. Сервер проверяет политики при каждом обращении, а не только при входе.</p>`;
  } catch (error) {
    body.innerHTML = `<p class="muted">${esc(describe(error.problem))}</p>`;
  }
}

// --- Журнал аудита -------------------------------------------------------------

async function loadAudit() {
  const body = $('#audit-body');
  try {
    const page = await call('GET', '/api/audit?limit=8');
    if (!page.events.length) {
      body.innerHTML = `<p class="muted">В журнале пока нет событий субъекта <code>${esc(page.subject)}</code>.</p>`;
      return;
    }
    const rows = page.events.map((event) => `<tr>
        <td>${esc(fmtDate(event.time))}</td>
        <td><code>${esc(event.method)}</code></td>
        <td><code>${esc(event.path)}</code></td>
        <td><span class="badge ${event.statusCode < 400 ? 'ok' : 'warn'}">${event.statusCode}</span></td>
      </tr>`).join('');
    body.innerHTML = `<div class="table-wrap"><table>
        <thead><tr><th>Время</th><th>Метод</th><th>Путь</th><th>HTTP</th></tr></thead>
        <tbody>${rows}</tbody></table></div>
      <p class="meta">Последние события субъекта <code>${esc(page.subject)}</code>. Значений секретов и токенов в журнале нет.</p>`;
  } catch (error) {
    const denied = error.problem?.problemType === 'urn:vault-api:problem:capability-denied';
    const text = denied
      ? 'У приложения нет права читать аудит: нужна политика с точным правилом sys/audit и операцией read (её создаёт prepare-demo.sh).'
      : describe(error.problem);
    body.innerHTML = `<p class="muted">${esc(text)}</p>`;
  }
}

async function refreshAll() {
  await loadStatus();
  await Promise.all([loadDatabase(), loadDocuments(), loadSecret(), loadHistory(null), loadCapabilities(), loadAudit()]);
}

resetDocumentForm();
refreshAll();
