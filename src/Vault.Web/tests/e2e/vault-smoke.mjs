import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { access, cp, mkdtemp, readFile, rm, stat } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const frontend = fileURLToPath(new URL('../../', import.meta.url));
const project = fileURLToPath(new URL('../../../Vault.Api/src/Vault.Api.Web/', import.meta.url));
const secrets = new Set();
const remember = value => { assert(value, 'Expected a temporary credential'); secrets.add(value); return value; };

function build(command, args, cwd) {
  const result = spawnSync(command, args, { cwd, stdio:'inherit', timeout:180000, shell:process.platform === 'win32' });
  if (result.error) throw result.error;
  assert.equal(result.status, 0, `${command} build failed`);
}

async function browserExecutable() {
  if (process.env.BROWSER_EXECUTABLE) return process.env.BROWSER_EXECUTABLE;
  for (const name of ['google-chrome', 'google-chrome-stable', 'chromium', 'chromium-browser', 'chrome']) {
    const find = spawnSync(process.platform === 'win32' ? 'where' : 'which', [name], { encoding:'utf8' });
    if (find.status === 0) return find.stdout.split(/\r?\n/)[0];
  }
  const installed = chromium.executablePath();
  try { await access(installed); return installed; }
  catch { throw new Error('Chrome/Chromium not found. Set BROWSER_EXECUTABLE to its executable path.'); }
}

function waitForApi(child) {
  return new Promise((resolve, reject) => {
    let output = '';
    const timeout = setTimeout(() => finish(new Error('Temporary Vault API did not start within 25 seconds.')), 25000);
    function finish(error, info) {
      clearTimeout(timeout);
      child.stdout.off('data', inspect);
      child.off('error', finish);
      child.off('exit', exited);
      if (error) reject(error); else resolve(info);
    }
    function exited(code) { finish(new Error(`Temporary Vault API exited before it was ready (${code}).`)); }
    function inspect(chunk) {
      output = (output + chunk).slice(-65536);
      const origin = output.match(/Now listening on:\s*(http:\/\/127\.0\.0\.1:\d+)/)?.[1];
      if (origin) finish(null, origin);
    }
    child.stdout.on('data', inspect);
    child.once('error', finish);
    child.once('exit', exited);
  });
}

async function scenario(browser, {origin, bootstrap, adminBootstrap}) {
  const page = await browser.newPage();
  page.setDefaultTimeout(8000);
  const pageErrors = [];
  page.on('pageerror', error => pageErrors.push(error.message));
  const dialog = page.getByRole('dialog');
  const button = (label, root = page) => root.getByRole('button', {name:label, exact:true});
  const click = (label, root) => button(label, root).click();
  const field = (key, root = dialog) => root.locator(`[name="${key}"]`);
  const fill = (key, value, root) => field(key, root).fill(value);
  const submit = async label => { await click(label, dialog); await dialog.waitFor({state:'hidden'}); };
  const output = async () => { const value = remember(await field('output-0').inputValue()); await submit('Готово'); return value; };
  const waitApi = (method, path) => page.waitForResponse(r => r.request().method() === method &&
    new URL(r.url()).pathname === `/v1${path}`);
  const row = v => page.getByRole('row').filter({hasText:new RegExp(`^v${v}[^0-9]`)});

  await page.goto(origin);
  await click('Инициализировать');
  await fill('token', bootstrap);
  await fill('shares', '5'); await fill('threshold', '3');
  await click('Инициализировать', dialog);
  const shares = await Promise.all(Array.from({length:5}, async (_, i) => remember(await field(`output-${i}`).inputValue())));
  assert.equal(new Set(shares).size, 5);
  await submit('Готово');
  for (const [step, index] of [0, 2, 2, 4].entries()) {
    await click('Внести долю ключа'); await fill('share', shares[index]);
    const pending = waitApi('POST', '/sys/unseal');
    await submit('Внести долю');
    const status = await (await pending).json();
    assert.equal(status.progress, [1, 2, 2, 0][step]);
    assert.equal(status.sealed, step < 3);
  }
  await click('Создать администратора'); await fill('token', adminBootstrap); await click('Создать', dialog);
  const admin = await output();
  const oversized = await page.request.post(`${origin}/v1/secrets/kv/too-large`, {
    headers:{Authorization:`Bearer ${admin}`}, data:{data:{value:'x'.repeat(256 * 1024)}},
  });
  assert.equal(oversized.status(), 413);
  assert.equal((await oversized.json()).type, 'urn:vault-api:problem:request-too-large');
  async function login(token) {
    await fill('token', token, page); await click('Войти');
    await page.getByRole('heading', {name:'Секреты', exact:true}).waitFor();
  }
  await login(admin);
  for (const value of ['9007199254740993', 'vault-smoke-second-value', 'vault-smoke-third-value']) remember(value);
  for (const path of ['team/item', 'private/item']) {
    await click('Создать секрет'); await fill('path', path); await fill('data', '{"value":9007199254740993}');
    await submit('Создать');
  }
  await click('team/'); await click('item');
  await click('Новая версия'); await fill('data', '{"value":"vault-smoke-second-value"}'); await submit('Записать');
  await click('Удалить', row(2)); await submit('Удалить версию');
  await page.getByText('Последняя версия удалена', {exact:true}).waitFor();
  await click('К списку'); await click('item');
  await click('Прочитать', row(1)); await page.locator('pre.payload').filter({hasText:'9007199254740993'}).waitFor();
  await click('Записать новую версию');
  assert.equal(await field('cas').inputValue(), '2');
  await fill('data', '{"value":"vault-smoke-third-value"}'); await submit('Записать');
  await click('Прочитать', row(3)); await page.locator('pre.payload').filter({hasText:'vault-smoke-third-value'}).waitFor();

  await click('Пользователи'); await click('Создать пользователя'); await fill('name', 'reader');
  await click('Сохранить', dialog); const reader = await output();
  await click('Роли'); await click('Создать роль'); await fill('name', 'team-reader'); await submit('Сохранить');
  await click('Политики'); await click('Создать политику'); await fill('name', 'team-kv');
  await fill('rules', '[{"path":"kv/team/*","capabilities":["read","list"]}]'); await submit('Сохранить');
  await click('Добавить'); await fill('name', 'team-reader'); await submit('Сохранить');

  const api = (method, path, status, token, data) => page.request.fetch(`${origin}/v1${path}`, {
    method, data, headers:token ? {Authorization:`Bearer ${token}`} : {},
  }).then(response => {
    assert.equal(response.status(), status, `${method} ${path}`);
    return response;
  });
  const pagedPath = '/secrets/kv/team/paged';
  await api('POST', pagedPath, 201, admin, {data:{}});
  for (let i = 1; i <= 50; i++) await api('PUT', pagedPath, 204, admin, {data:{}, cas:i});
  await click('Секреты'); await click('team/'); await click('paged');
  await row(51).waitFor();
  assert.equal(await row(1).count(), 0);
  await click('Более ранние версии'); await row(1).waitFor();
  await click('Новая версия');
  assert.equal(await field('cas').inputValue(), '51');
  await submit('Отмена');
  await click('К последним версиям'); await row(51).waitFor();

  await click('AppRole'); await click('Создать AppRole');
  await fill('name', 'worker'); await fill('tokenTtlSeconds', '600'); await submit('Создать');
  await click('Добавить'); await fill('name', 'team-reader'); await submit('Сохранить');
  await click('К списку'); await click('worker');
  const workerId = remember(await field('roleId', page).inputValue());
  await click('Выпустить SecretID'); await fill('maxUses', '2'); await click('Выпустить', dialog);
  const workerSecret = await output();
  await click('Выйти'); await click('Войти через AppRole');
  await fill('roleId', workerId); await fill('secretId', workerSecret); await submit('Войти');
  await button('team/').waitFor();
  assert.equal(await button('AppRole').count(), 0);
  assert.equal(await button('private/').count(), 0);
  await click('Выйти'); await login(admin);
  await click('AppRole'); await click('worker');
  await click('Отозвать'); await submit('Отозвать');
  await page.getByText('Нет действующих SecretID', {exact:true}).waitFor();
  await api('POST', '/auth/approle/login', 401, null, {roleId:workerId, secretId:workerSecret});
  await click('Отключить'); await submit('Отключить');
  assert.equal(await button('Выпустить SecretID').count(), 0);
  await click('Включить'); await submit('Включить');
  await button('Выпустить SecretID').waitFor();

  const rolePath = '/auth/approle/roles/reader';
  const {roleId} = await (await api('POST', rolePath, 201, admin, {})).json();
  const secretId = remember((await (await api('POST', `${rolePath}/secret-ids`, 201, admin, {})).json()).secretId);
  const appRole = remember((await (await api('POST', '/auth/approle/login', 200, null, {roleId, secretId})).json()).token);
  await api('GET', '/secrets/kv/team/item', 403, appRole);
  await click('Роли'); await click('team-reader');
  const subjects = page.locator('section').filter({has:page.getByRole('heading', {name:'Субъекты', exact:true})});
  await click('Добавить', subjects);
  await dialog.getByLabel('Тип субъекта').selectOption({label:'AppRole'});
  await fill('name', 'reader'); await submit('Сохранить');
  await subjects.getByText('approle/reader', {exact:true}).waitFor();
  await api('GET', '/secrets/kv/team/item', 200, appRole);
  await api('GET', '/secrets/kv/team/item', 403, reader);

  await click('Пользователи'); await click('reader'); await click('Добавить');
  await fill('name', 'team-reader'); await submit('Сохранить');
  const grants = page.locator('section').filter({has:page.getByRole('heading', {name:'Эффективные права', exact:true})});
  await grants.getByText('team-kv', {exact:true}).waitFor();

  const password = remember('  userpass fixture password  ');
  await click('Задать пароль');
  await fill('password', password); await fill('repeat', password); await submit('Сохранить');
  await button('Сменить пароль').waitFor();
  await click('Выйти'); await click('Войти по паролю');
  await fill('username', 'reader'); await fill('password', password); await submit('Войти');
  await button('team/').waitFor();
  assert.equal(await button('private/').count(), 0);
  await click('Выйти'); await login(reader);
  assert.equal(await button('private/').count(), 0);
  assert.equal(await button('Пользователи').count(), 0);
  assert.equal(await button('Создать секрет').count(), 0);
  await click('team/'); await click('item'); await click('Прочитать', row(3));
  await page.locator('pre.payload').filter({hasText:'vault-smoke-third-value'}).waitFor();
  assert.equal(await button('Новая версия').count(), 0);
  assert.equal(await button('Удалить', row(3)).count(), 0);
  // UI visibility is not the authorization boundary; verify regular API denials as reader.
  for (const [method, path, body] of [
    ['GET', '/secrets/kv/private/item'], ['PUT', '/secrets/kv/team/item', '{"data":{}}'],
    ['DELETE', '/secrets/kv/team/item?version=3'], ['GET', '/sys/users/reader'],
  ]) {
    const response = await page.request.fetch(`${origin}/v1${path}`, {
      method, data:body, headers:{Authorization:`Bearer ${reader}`, ...(body && {'Content-Type':'application/json'})},
    });
    assert.equal(response.status(), 403, `${method} ${path}`);
    const problem = await response.json();
    assert.equal(problem.type, `urn:vault-api:problem:${path.startsWith('/sys') ? 'administrator-required' : 'capability-denied'}`);
  }

  await click('Выйти'); await login(admin); await click('Аудит'); await page.locator('table').waitFor();
  for (const [key, value] of Object.entries({subject:'user/reader', method:'GET', path:'/v1/secrets/', statusCode:'200', limit:'1'}))
    await fill(key, value, page);
  const filtered = waitApi('GET', '/sys/audit'); await click('Применить');
  const first = await (await filtered).json();
  assert.equal(first.events.length, 1);
  assert.equal(first.events[0].subjectName, 'reader');
  assert.equal(first.events[0].method, 'GET');
  assert(first.events[0].path.startsWith('/v1/secrets/'));
  assert.equal(first.events[0].statusCode, 200);
  assert(first.nextBefore);
  const newEvent = await page.request.get(`${origin}/v1/secrets/kv/team/item`, {
    headers:{Authorization:`Bearer ${reader}`},
  });
  assert.equal(newEvent.status(), 200);
  const ids = () => page.locator('tbody tr td:last-child').allTextContents();
  await click('Далее'); await page.getByText('Страница 2', {exact:true}).waitFor();
  assert.notDeepEqual(await ids(), first.events.map(x => x.requestId));
  await click('Назад'); await page.getByText('Страница 1', {exact:true}).waitFor();
  assert.deepEqual(await ids(), first.events.map(x => x.requestId));
  const preset = waitApi('GET', '/sys/audit'); await click('Последний час');
  const ranged = await preset;
  assert.equal(ranged.status(), 200);
  assert(new URL(ranged.url()).searchParams.get('from')?.endsWith('Z'));
  assert.equal(pageErrors.length, 0, "The browser reported a JavaScript error.");
}

let temp, server, browser;
try {
  const executablePath = await browserExecutable();
  build('npm', ['run', 'build'], frontend);
  build('dotnet', ['build', 'Vault.Api.Web.csproj'], project);
  temp = await mkdtemp(join(tmpdir(), 'vault-console-e2e-'));
  const bootstrapFile = join(temp, 'bootstrap');
  await cp(join(frontend, 'dist'), join(temp, 'wwwroot'), {recursive:true});
  server = spawn('dotnet', [join(project, 'bin/Debug/net10.0/Vault.Api.Web.dll'), '--urls', 'http://127.0.0.1:0', '--contentRoot', temp], {
    cwd:temp,
    stdio:['ignore', 'pipe', 'pipe'],
    env:{...process.env, ASPNETCORE_ENVIRONMENT:'Production', DOTNET_ENVIRONMENT:'Production',
      ConnectionStrings__Vault:'Data Source=vault.db;Pooling=False', Vault__BootstrapFile:bootstrapFile, Logging__LogLevel__Default:'Information',
      Logging__LogLevel__Microsoft_Hosting_Lifetime:'Information'},
  });
  let serverOutput = '';
  server.stdout.on('data', chunk => { serverOutput += chunk; });
  server.stderr.on('data', chunk => { serverOutput += chunk; });
  const origin = await waitForApi(server);
  if (process.platform !== 'win32') assert.equal((await stat(bootstrapFile)).mode & 0o777, 0o600);
  const credentials = await readFile(bootstrapFile, 'utf8');
  const bootstrap = remember(credentials.match(/^Vault bootstrap token[^\n]*: (\S+)$/m)?.[1]);
  const adminBootstrap = remember(credentials.match(/^Vault admin bootstrap token[^\n]*: (\S+)$/m)?.[1]);
  await rm(bootstrapFile);
  browser = await chromium.launch({executablePath});
  await scenario(browser, {origin, bootstrap, adminBootstrap});
  assert(![...secrets].some(secret => serverOutput.includes(secret)), 'Sensitive material appeared in API process output.');
  console.log('PASS: 3/5 unseal, login, KV version lifecycle and history paging, scoped access, AppRole binding, audit and pagination.');
} catch (error) {
  let message = error.stack ?? String(error);
  for (const secret of secrets) message = message.replaceAll(secret, '<redacted>');
  console.error(message);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (server?.pid && server.exitCode === null && server.signalCode === null)
    await new Promise(resolve => { server.once('exit', resolve); server.kill(); });
  if (temp) await rm(temp, {recursive:true, force:true});
}
