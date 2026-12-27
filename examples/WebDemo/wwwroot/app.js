// Клиент демо-страницы: обращается только к маршрутам /api/* этого же приложения.
// Все вызовы Vault.Sdk выполняются на сервере (см. VaultGateway.cs).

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
};

const state = { secretPath: 'kv/demo/app' };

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

function showSecretError(error) {
  const box = $('#secret-error');
  box.textContent = error;
  box.hidden = !error;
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
    $('#secret-path').textContent = status.secretPath;
    document.querySelectorAll('code.path-ref').forEach((node) => { node.textContent = status.secretPath; });
  } catch (error) {
    $('#status-badges').innerHTML = '<span class="badge warn">Vault: нет связи</span>';
  }
}

// --- Секрет: чтение и запись с CAS ---------------------------------------------

async function loadSecret() {
  showSecretError('');
  const badge = $('#secret-version');
  try {
    const secret = await call('GET', '/api/secret');
    const form = $('#secret-form');
    form.elements.serviceName.value = secret.data?.serviceName ?? '';
    form.elements.databaseHost.value = secret.data?.databaseHost ?? '';
    form.elements.databasePort.value = secret.data?.databasePort ?? '';
    form.elements.apiKey.value = secret.data?.apiKey ?? '';
    form.elements.cas.value = secret.version ?? 0;
    badge.textContent = `Версия ${secret.version ?? '—'}`;
    badge.className = 'badge ok';
    $('#secret-meta').textContent = `Создана: ${fmtDate(secret.createdAt)} · данные получены через Kv.ReadAsync<AppConfig>("${secret.path.replace('kv/', '')}")`;
  } catch (error) {
    badge.textContent = 'Недоступно';
    badge.className = 'badge warn';
    showSecretError(describe(error.problem));
  }
}

$('#secret-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const values = new FormData(form);
  const body = {
    data: {
      serviceName: String(values.get('serviceName')).trim(),
      databaseHost: String(values.get('databaseHost')).trim(),
      databasePort: Number(values.get('databasePort')),
      apiKey: String(values.get('apiKey')).trim(),
    },
    cas: Number(values.get('cas')),
  };

  const button = form.querySelector('button[type=submit]');
  button.disabled = true;
  notice('');
  try {
    const result = await call('POST', '/api/secret', body);
    notice(`Записана версия ${result.version}: POST /api/secret → Kv.${body.cas === 0 ? 'CreateAsync' : 'UpdateAsync'}(path, data, cas: ${body.cas})`);
    showSecretError('');
    await Promise.all([loadSecret(), loadHistory(null), loadAudit()]);
  } catch (error) {
    showSecretError(describe(error.problem));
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
  await Promise.all([loadSecret(), loadHistory(null), loadCapabilities(), loadAudit()]);
}

refreshAll();
