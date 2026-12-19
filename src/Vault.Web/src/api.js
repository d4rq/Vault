import { isLosslessNumber, parse as parseLossless, stringify as stringifyLossless } from 'lossless-json';

export class ApiError extends Error {
  constructor(status, message, type) {
    super(message);
    this.status = status;
    this.type = type;
  }
}

export const isSealed = error => error.type === 'urn:vault-api:problem:sealed' || (!error.type && error.status === 503);

export async function request(path, { method = 'GET', token, body, headers, lossless = false } = {}) {
  const response = await fetch(`/v1${path}`, {
    method, cache: 'no-store', redirect: 'error', credentials: 'omit',
    headers: {
      Accept: 'application/json', ...headers,
      ...(token && { Authorization: `Bearer ${token}` }),
      ...(body !== undefined && { 'Content-Type': 'application/json' }),
    },
    body: body === undefined ? undefined : (lossless ? stringifyLossless(body) : JSON.stringify(body)),
  }).catch(() => { throw new Error('Не удалось связаться с API. Проверьте, что сервер запущен.'); });
  const payload = /json/i.test(response.headers.get('content-type') ?? '')
    ? (lossless && response.ok ? parseLossless(await response.text()) : await response.json()) : null;
  if (!response.ok) {
    throw new ApiError(response.status, payload?.detail || payload?.title || 'Запрос не выполнен.', payload?.type);
  }
  return { data: payload, version: response.headers.get('X-Vault-Secret-Version') };
}

const segment = /^[a-z0-9][a-z0-9._-]{0,63}$/;
export function name(value) {
  if (!segment.test(value)) throw new Error('Используйте строчные латинские буквы, цифры, точки, дефисы и подчёркивания; начните с буквы или цифры.');
  return encodeURIComponent(value);
}

export function path(value, mount = 'kv') {
  if (mount.length + 1 + value.length > 512) throw new Error('Путь вместе с именем движка не может быть длиннее 512 символов.');
  return value.split('/').map(name).join('/');
}

export function version(value, allowZero = false) {
  if (!/^(?:0|[1-9]\d*)$/.test(value) || (!allowZero && value === '0') || BigInt(value) > 9223372036854775807n) {
    throw new Error(allowZero ? 'CAS должен быть целым числом от 0 до 9223372036854775807.' : 'Введите положительный номер версии.');
  }
  return value;
}

export function json(value) {
  try { return JSON.parse(value); }
  catch { throw new Error('Проверьте синтаксис JSON.'); }
}

export function secretData(text) {
  let value;
  try { value = parseLossless(text); }
  catch { throw new Error('Проверьте синтаксис JSON и убедитесь, что ключи не повторяются.'); }
  if (!value || typeof value !== 'object' || Array.isArray(value) || isLosslessNumber(value))
    throw new Error('Значение секрета должно быть объектом JSON.');
  return value;
}

export const prettySecret = value => stringifyLossless(value, null, 2);

export const secrets = (key = '', mount = 'kv') =>
  `/secrets/${name(mount)}${key ? `/${path(key, mount)}` : ''}`;
export const history = (key, v, mount = 'kv') =>
  `/secret-versions/${name(mount)}/${v === undefined ? '' : `${version(String(v))}/`}${path(key, mount)}`;

export function historyPage(key, before, mount = 'kv') {
  const params = new URLSearchParams({limit: 50});
  if (before) params.set('before', version(before));
  return `${history(key, undefined, mount)}?${params}`;
}
