import test from 'node:test';
import assert from 'node:assert/strict';
import { history, historyPage, prettySecret, request, secretData, secrets } from '../../src/api.js';
import { secretsView } from '../../src/views.js';

test('secret paths validate the mount and count it towards the path limit', () => {
  assert.equal(secrets('', 'plain'), '/secrets/plain');
  assert.equal(history('team/item', 2, 'other'), '/secret-versions/other/2/team/item');
  assert.equal(historyPage('item', undefined, 'other'), '/secret-versions/other/item?limit=50');
  assert.throws(() => secrets('item', 'bad/mount'));
  const key = 'a/'.repeat(254) + 'b';
  assert.equal(secrets(key), `/secrets/kv/${key}`);
  assert.throws(() => secrets(key, 'plain'));
});

test('secret JSON and version IDs round-trip without rounding', async t => {
  const source = '{"large":9007199254740993,"precise":0.1234567890123456789,"exponent":1e400}';
  const response = `{"data":${source},"metadata":{"version":9007199254740995}}`;
  t.mock.method(globalThis, 'fetch', async (_url, options) => {
    assert.equal(options.body, `{"data":${source},"cas":"9007199254740994"}`);
    return new Response(response, {headers:{'Content-Type':'application/json'}});
  });
  const {data} = await request('/secrets/kv/test/item', {
    method:'POST', body:{data:secretData(source), cas:'9007199254740994'}, lossless:true,
  });
  assert.equal(String(data.metadata.version), '9007199254740995');
  for (const number of ['9007199254740993', '0.1234567890123456789', '1e400']) assert.ok(prettySecret(data.data).includes(number));
  assert.throws(() => secretData('42'), /объектом/);
  assert.throws(() => secretData('{'), /синтаксис/);
});

test('secret card uses create instead of update after latest is deleted or destroyed', () => {
  const state = {secret:'test/item', folder:'test', rights:{capabilities:['read','create','update']}};
  assert.match(secretsView({...state, versions:[{version:2}], latestVersion:{version:2}}), /data-action="update-secret"/);
  for (const versions of [[{version:2, deletedAt:'2020-01-01T00:00:00Z'}, {version:1}],
    [{version:2, destroyedAt:'2020-01-01T00:00:00Z'}, {version:1}], []]) {
    const html = secretsView({...state, versions, latestVersion:versions[0]});
    assert.match(html, /data-action="recreate-secret"/);
    assert.doesNotMatch(html, /data-action="update-secret"/);
    const reader = secretsView({...state, versions, latestVersion:versions[0], rights:{capabilities:['read']}});
    assert.doesNotMatch(reader, /data-action="(?:recreate|update)-secret"/);
  }
});

test('history paging preserves an exact cursor and uses latest version for edit actions', () => {
  assert.equal(historyPage('test/item', '9007199254740993'),
    '/secret-versions/kv/test/item?limit=50&before=9007199254740993');
  const html = secretsView({secret:'test/item', folder:'test', rights:{capabilities:['read','create','update']},
    versions:[{version:1}], latestVersion:{version:51, deletedAt:'2026-01-01T00:00:00Z'}, historyBefore:'2'});
  assert.match(html, /data-action="history-latest"/);
  assert.match(html, /data-action="recreate-secret"/);
  assert.doesNotMatch(html, /data-action="update-secret"/);
});
