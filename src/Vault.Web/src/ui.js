const icons = {
  vault: '<path d="M2 3h20L12 22 2 3Z" fill="currentColor" stroke="none"/><path d="M8 7h2v2H8zm4 0h2v2h-2zm-2 4h2v2h-2zm4 0h2v2h-2zm-2 4h2v2h-2z" fill="#151821" stroke="none"/>',
  key: '<circle cx="8" cy="9" r="4"/><path d="m11 12 8 8m-3-3 3-3m-6 0 3-3"/>',
  shield: '<path d="M12 22s8-4 8-11V5l-8-3-8 3v6c0 7 8 11 8 11Z"/><path d="m9 12 2 2 4-4"/>',
  users: '<circle cx="9" cy="7" r="3"/><path d="M3 20v-2a5 5 0 0 1 5-5h2a5 5 0 0 1 5 5v2m1-16a3 3 0 0 1 0 6m4 10v-2a5 5 0 0 0-3-4"/>',
  file: '<path d="M6 3h8l4 4v14H6zM14 3v5h4M9 12h6m-6 4h6"/>',
  audit: '<path d="M4 19h16M4 15l5-5 4 3 7-8m-4 0h4v4"/>',
  lock: '<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 5v2"/>',
  refresh: '<path d="M20 11a8 8 0 1 0-2 6m2-11v5h-5"/>',
  folder: '<path d="M3 5h7l2 3h9v12H3z"/>',
  chevron: '<path d="m9 6 6 6-6 6"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  search: '<circle cx="10" cy="10" r="5"/><path d="m14 14 5 5"/>',
  exit: '<path d="M10 5H5v14h5m3-12 5 5-5 5m-4-5h9"/>',
  close: '<path d="m6 6 12 12M18 6 6 18"/>',
  eye: '<path d="M2 12s4-6 10-6 10 6 10 6-4 6-10 6-10-6-10-6Z"/><circle cx="12" cy="12" r="2"/>',
};
export const icon = key => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${icons[key] ?? ''}</svg>`;
export const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({ '&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;' })[c]);
export const code = value => `<code>${esc(value)}</code>`;
export const pretty = value => JSON.stringify(value, null, 2);
export const button = (label, action, { value, style = '', glyph, disabled } = {}) =>
  `<button type="button" class="btn ${style}" data-action="${action}" ${value === undefined ? '' : `data-value="${esc(value)}"`} ${disabled ? 'disabled' : ''}>${glyph ? icon(glyph) : ''}${esc(label)}</button>`;
export const input = (key, label, { value = '', type = 'text', hint, optional, attrs = '', placeholder = '' } = {}) =>
  `<label class="field"><span>${esc(label)}</span><input name="${key}" type="${type}" value="${esc(value)}" placeholder="${esc(placeholder)}" ${optional ? '' : 'required'} ${attrs}>${hint ? `<small>${esc(hint)}</small>` : ''}</label>`;
export const textarea = (key, label, value = '', hint = '', readOnly = false) =>
  `<label class="field"><span>${esc(label)}</span><textarea name="${key}" ${readOnly ? 'readonly rows="2"' : 'required rows="7"'} spellcheck="false">${esc(value)}</textarea>${hint ? `<small>${esc(hint)}</small>` : ''}</label>`;
export const badge = (label, tone = '') => `<span class="badge ${tone}">${esc(label)}</span>`;
export const empty = (glyph, title, description = '') => `<div class="empty"><span class="tile">${icon(glyph)}</span><strong>${esc(title)}</strong>${description ? `<p>${esc(description)}</p>` : ''}</div>`;
export const date = value => value ? new Date(value).toLocaleString('ru-RU') : '—';
export const table = (labels, rows) => `<div class="table-wrap"><table><thead><tr>${labels.map(label => `<th>${esc(label)}</th>`).join('')}</tr></thead><tbody>${rows.map(cells => `<tr>${cells.map(cell => `<td>${cell}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`;
