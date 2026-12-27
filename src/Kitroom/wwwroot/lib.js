// Small helpers shared by the app.
export const $ = id => document.getElementById(id);

/** Escapes text before it goes into HTML. Every value from the server passes through this. */
export const E = s => String(s ?? '').replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);

export class ApiError extends Error { constructor(status, message) { super(message); this.status = status; } }

export async function api(path, body, method = body === undefined ? 'GET' : 'POST') {
  let response;
  try {
    response = await fetch('/api' + path, {
      method,
      headers: method === 'GET' ? {} : { 'Content-Type': 'application/json', 'X-Kitroom': '1' },
      body: method === 'GET' ? undefined : JSON.stringify(body ?? {}),
    });
  } catch { throw new ApiError(0, 'Kitroom could not reach the server. Check your connection, then try again.'); }
  if (response.status === 204) return null;
  const data = await response.json().catch(() => null);
  if (!response.ok) throw new ApiError(response.status, data?.error ?? 'Something went wrong. Check the details, then try again.');
  return data;
}

const pad = n => String(n).padStart(2, '0');
/** Today plus some days, as yyyy-mm-dd in local time. */
export const iso = (days = 0, months = 0) => { const d = new Date(); d.setHours(12); d.setMonth(d.getMonth() + months); d.setDate(d.getDate() + days); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
const toDate = s => new Date(s.length === 10 ? s + 'T12:00' : s);
export const fmt = s => { const d = toDate(s); return d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric' }); };
export const stamp = s => `${fmt(s)}, ${toDate(s).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}`;
export const rel = n => n === 0 ? 'today' : n === 1 ? 'tomorrow' : n === -1 ? 'yesterday' : n > 0 ? `in ${n} days` : `${-n} days ago`;
export const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;
export const money = n => '£' + Number(n).toLocaleString('en-GB', { maximumFractionDigits: 0 });

// Code 39: nine bars and spaces per character, n = narrow, w = wide. Any USB or phone scanner reads it.
const CODE39 = { 0: 'nnnwwnwnn', 1: 'wnnwnnnnw', 2: 'nnwwnnnnw', 3: 'wnwwnnnnn', 4: 'nnnwwnnnw', 5: 'wnnwwnnnn', 6: 'nnwwwnnnn', 7: 'nnnwnnwnw', 8: 'wnnwnnwnn', 9: 'nnwwnnwnn', L: 'nnwnnnnww', F: 'nnwnwwnnn', '-': 'nwnnnnwnw', '*': 'nwnnwnwnn' };
export function barcode(text) {
  let x = 10, bars = '';
  for (const char of `*${text}*`) {
    [...(CODE39[char] ?? '')].forEach((w, i) => { const width = w === 'w' ? 3 : 1; if (i % 2 === 0) bars += `M${x} 0h${width}v10h-${width}z`; x += width; });
    x += 1;
  }
  return `<svg class="bc" viewBox="0 0 ${x + 9} 10" preserveAspectRatio="none" shape-rendering="crispEdges" aria-hidden="true"><path d="${bars}"/></svg>`;
}
