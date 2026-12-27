import { $, E, api, iso, fmt, stamp, rel, plural, money, barcode } from './lib.js';

let me = null, session = null, items = [], undoTimer, submit = null;
const filter = { q: '', type: '', status: '', page: 0 };
const isIt = () => me.role === 'it';

// ---------- Pieces of the page ----------
const STATUS = { stock: ['In stock', 'info'], assigned: ['Assigned', 'ok'], repair: ['In repair', 'warn'], retired: ['Retired', 'off'] };
const REQUEST = { manager: ['Waiting for manager', 'warn'], it: ['With IT', 'info'], done: ['Done', 'ok'], declined: ['Declined', 'bad'], cancelled: ['Cancelled', 'off'] };
const head = (title, text, buttons = '') => `<div class="head"><div><h1>${title}</h1><p>${text}</p></div>${buttons && `<div class="foot">${buttons}</div>`}</div>`;
const section = (title, body) => `<section><h2>${title}</h2>${body}</section>`;
const empty = (title, text = '') => `<div class="empty"><b>${title}</b>${text && `<span class="m">${text}</span>`}</div>`;
const rows = (list, draw, none) => list.length ? `<div class="rows">${list.map(draw).join('')}</div>` : none;
const open = (dialog, id, text, look = '') => `<button type="button" class="btn ${look}" data-a="open" data-d="${dialog}" data-v="${id}">${text}</button>`;
const options = (list, selected) => list.map(([v, t]) => `<option value="${E(v)}" ${String(v) === String(selected) ? 'selected' : ''}>${E(t)}</option>`).join('');
const field = (label, control, hint = '') => `<label>${label}${hint && `<span class="hint">${hint}</span>`}${control}</label>`;
const input = (name, more = '') => `<input id="f-${name}" name="${name}" ${more}>`;
const select = (name, list, selected) => `<select id="f-${name}" name="${name}">${options(list, selected)}</select>`;
const actions = (text, look = 'p') => `<p class="err" role="alert"></p><div class="foot"><button type="button" class="btn" data-a="close">Cancel</button><button class="btn ${look}">${text}</button></div>`;

const assetRow = a => `<button class="row" data-a="open" data-d="asset" data-v="${a.id}"><span><b class="tag">${E(a.tag)}</b> ${E(a.model)}<br><small>${a.owner ? E(a.owner) : `${E(a.type)}, serial ${E(a.serial)}`}</small></span>
  <span class="st ${STATUS[a.status][1]}">${STATUS[a.status][0]}${a.overdue ? `<br><small class="st bad">Due back ${fmt(a.due_back)}</small>` : a.warranty_days <= 60 && a.status !== 'retired' ? `<br><small>Warranty ${a.warranty_days < 0 ? 'ended' : 'ends'} ${fmt(a.warranty)}</small>` : ''}</span></button>`;
const label = a => `<button class="label" data-a="open" data-d="asset" data-v="${a.id}"><span class="h"><span>${E(a.type)}</span><span>${a.due_back ? 'Due back ' + fmt(a.due_back) : 'Company property'}</span></span><span class="b"><span class="tag">${E(a.tag)}</span><span>${E(a.model)}</span><small>Serial ${E(a.serial)}</small>${barcode(a.tag)}</span></button>`;
const route = r => {
  if (r.status === 'cancelled') return '';
  const reached = { manager: 1, it: 2, done: 4, declined: 1 }[r.status], declined = r.status === 'declined';
  return `<div class="route">${['Requested', declined ? 'Declined' : 'Manager', 'IT', r.kind === 'access' ? 'Access given' : 'Handed over'].map((t, i) => `<span class="${declined && i === 1 ? 'no' : i < reached ? 'on' : ''}">${t}</span>`).join('')}</div>`;
};
const requestRow = (r, buttons = '') => `<div class="row"><div><b>${E(r.item)}</b> for ${E(r.person)}<br><small>${E(r.reason)}</small></div><div class="acts">${open('request', r.id, r.comments ? plural(r.comments, 'message') : 'Details')}${buttons}</div>${route(r)}</div>`;
const fulfilButton = r => open('fulfil', r.id, r.kind === 'access' ? 'Give access' : 'Assign kit', 'p');
const decideButtons = r => open('decline', r.id, 'Decline') + `<button class="btn p" data-a="approve" data-v="${r.id}">Approve</button>`;
const inProgress = p => p.done < p.steps;
const personRow = p => `<button class="row" data-a="open" data-d="person" data-v="${p.id}"><span><b>${E(p.name)}</b><br><small>${E(p.job)}, ${E(p.team)}</small></span>
  <span class="st ${!p.active ? 'off' : inProgress(p) ? (p.days <= 5 ? 'warn' : 'info') : 'off'}">${!p.active ? 'Account closed' : `${p.leave_date ? (p.days < 0 ? 'Left' : 'Leaves') : p.days >= 0 ? 'Starts' : 'Since'} ${p.days >= -14 ? rel(p.days) : fmt(p.leave_date ?? p.start_date)}`}</span>
  ${inProgress(p) ? `<span class="pg"><i style="width:${p.done / p.steps * 100}%"></i></span><small>${p.done} of ${p.steps} steps done</small>` : ''}</button>`;
const history = list => `<div class="rows">${list.map(e => `<div class="row"><span>${E(e.text)}${e.actor ? `<br><small>${E(e.actor)}</small>` : ''}</span><small>${stamp(e.at)}</small></div>`).join('')}</div>`;
const newRequest = open('newrequest', '', 'New request', 'p');
const barsList = (list, value, text) => { const top = Math.max(...list.map(value), 1); return list.map(x => `<div class="hb"><b>${E(x.name)}</b><span>${text(x)}</span><i><b style="width:${value(x) / top * 100}%"></b></i></div>`).join('') || empty('Nothing to show yet'); };

// ---------- Pages ----------
const NAV = { it: [['home', 'Overview'], ['requests', 'Requests'], ['assets', 'Assets'], ['people', 'People'], ['more', 'More']], manager: [['home', 'Approvals'], ['people', 'My team'], ['history', 'History'], ['kit', 'My kit']], staff: [['home', 'My kit'], ['requests', 'My requests']] };
const query = () => new URLSearchParams(Object.entries(filter).filter(([, v]) => v !== '')).toString();

async function myKit() {
  const [p, list] = await Promise.all([api('/people/me'), api('/requests?scope=mine')]), openOnes = list.filter(r => ['manager', 'it'].includes(r.status));
  return head(`Hello ${E(me.name.split(' ')[0])}, this is your kit`, 'Quote the tag on the label when you contact IT.', newRequest)
    + (p.assets.length ? `<div class="labels">${p.assets.map(label).join('')}</div>` : empty('No kit assigned', 'Make a request to get started.'))
    + `<div class="cols">${section('On its way', rows(openOnes, r => requestRow(r), empty('Nothing on its way', 'Requests you make appear here.')))}${section('Your access', rows(p.access, a => `<div class="row"><b>${E(a.name)}</b><span class="st ok">Active since ${fmt(a.at)}</span></div>`, empty('No extra access', 'Request a system or shared drive.')))}</div>`;
}

const PAGES = {
  async 'it-home'() {
    const o = await api('/overview'), low = o.types.filter(t => t.free < t.min_stock);
    return head('Kit and requests today', `${plural(o.requests.length, 'approved request')} to fulfil, ${plural(o.moves.filter(p => !p.leave_date).length, 'starter')} and ${plural(o.moves.filter(p => p.leave_date).length, 'leaver')} in progress.`, open('newasset', '', 'Add asset', 'p'))
      + `<section class="shelf"><h2>Where the kit is</h2>${o.types.map(t => { const list = o.assets.filter(a => a.item_id === t.id); return `<div class="sh"><b>${E(t.name)}s</b><div class="cells">${list.slice(0, 60).map(a => `<button class="${a.status}" data-a="open" data-d="asset" data-v="${a.id}" title="${E(a.tag)}" aria-label="${E(a.tag)}, ${STATUS[a.status][0]}${a.owner ? ', ' + E(a.owner) : ''}"></button>`).join('')}${list.length > 60 ? `<small>and ${list.length - 60} more</small>` : ''}</div><span class="st ${t.free < t.min_stock ? 'bad' : ''}">${t.free} free</span></div>`; }).join('')}
        <div class="key"><span><i class="assigned"></i>Assigned</span><span><i style="background:var(--rep);border-color:var(--rep)"></i>In repair</span><span><i></i>In stock</span><span>Tap a square to open it</span></div></section>`
      + (o.overdue.length ? section('Loans overdue', rows(o.overdue, assetRow)) : '')
      + `<div class="cols">${section('Ready to fulfil', rows(o.requests, r => requestRow(r, fulfilButton(r)), empty('Nothing to fulfil', 'Approved requests appear here.')))}${section('Starters and leavers', rows(o.moves, personRow, empty('No one in progress', 'Add a starter from People.')))}</div>`
      + `<div class="cols">${section('Warranty ending within 60 days', rows(o.warranties, assetRow, empty('No warranties ending soon')))}${section('Reorder', rows(low, t => `<div class="row"><span><b>${E(t.name)}s</b><br><small>Keep at least ${t.min_stock} in stock</small></span><span class="st bad">${t.free} left</span></div>`, empty('Stock is healthy', 'Every type is at or above its minimum.')))}</div>`;
  },
  async 'it-requests'() {
    const list = await api('/requests?scope=all'), by = (...s) => list.filter(r => s.includes(r.status));
    return head('Requests', 'Managers approve first, then IT fulfils.', newRequest)
      + section('Ready to fulfil', rows(by('it'), r => requestRow(r, fulfilButton(r)), empty('Nothing to fulfil', 'Approved requests appear here.')))
      + section('Waiting for a manager', rows(by('manager'), r => requestRow(r), empty('Nothing waiting')))
      + section('Closed', rows(by('done', 'declined', 'cancelled'), r => requestRow(r), empty('No closed requests yet')));
  },
  async 'it-assets'() {
    await loadItems();
    return head('Asset register', 'Search by tag, model, serial number or person. A barcode scanner works in the search box too.', open('import', '', 'Import') + open('newasset', '', 'Add asset', 'p'))
      + `<div class="tools"><input id="q" type="search" aria-label="Search assets" placeholder="Search or scan" value="${E(filter.q)}"><select id="ftype" aria-label="Type">${options([['', 'All types'], ...equipment()], filter.type)}</select><select id="fstatus" aria-label="Status">${options([['', 'Any status'], ...Object.entries(STATUS).map(([k, v]) => [k, v[0]])], filter.status)}</select></div><div id="list">${await assetList()}</div>`;
  },
  async 'it-people'() {
    const list = await api('/people');
    return head('People', 'Starters, leavers and who holds what.', open('starter', '', 'Add starter', 'p'))
      + section('In progress', rows(list.filter(inProgress), personRow, empty('No one in progress', 'Add a starter to create their checklist.')))
      + section('Everyone else', rows(list.filter(p => !inProgress(p)), personRow, empty('No one else yet')));
  },
  async 'it-more'() {
    const link = (v, t, d) => `<button class="row" data-a="go" data-v="${v}"><span><b>${t}</b><br><small>${d}</small></span><span class="st info">Open</span></button>`;
    return head('More', 'Reports, history and set-up.') + `<div class="rows">${link('reports', 'Reports', 'Cost, age of kit and what people ask for')}${link('activity', 'Activity', 'Every change, who made it and when')}${link('catalogue', 'Catalogue', 'What people can request and minimum stock levels')}${link('kit', 'My kit', 'Your own equipment and requests')}</div>`;
  },
  async 'it-reports'() {
    const r = await api('/reports'), s = r.summary;
    return head('Reports', 'Live figures from the register. Retired assets are left out.', '<a class="btn" style="text-decoration:none" href="/api/assets.csv" download>Download register</a>')
      + `<div class="figs"><span><b>${money(s.cost)}</b>Purchase cost</span><span><b>${s.assets ? Math.round(s.assigned / s.assets * 100) : 0}%</b>In use, ${s.assigned} of ${s.assets}</span><span><b>${s.out_of_warranty}</b>Out of warranty</span><span><b>${s.days_to_finish ?? 'None yet'}</b>${s.days_to_finish === null ? 'Requests finished' : 'Days to finish a request'}</span></div>`
      + `<div class="cols">${section('Cost by team', barsList(r.teams, x => Number(x.cost), x => `${money(x.cost)}, ${plural(x.assets, 'item')}`))}${section('Age of kit', barsList(r.years, x => x.assets, x => plural(x.assets, 'item')))}</div>${section('Most requested in 90 days', barsList(r.wanted, x => x.requests, x => plural(x.requests, 'request')))}`;
  },
  async 'it-activity'() { const list = await api('/events'); return head('Activity', 'Entries cannot be edited from the app.') + `<div id="events">${history(list)}</div>${list.length === 50 ? `<button class="btn" data-a="older" data-v="${list.at(-1).id}">Show older</button>` : ''}`; },
  async 'it-catalogue'() {
    await loadItems();
    const draw = i => `<button class="row" data-a="open" data-d="item" data-v="${i.id}"><b>${E(i.name)}</b><span class="st info">${i.kind === 'equipment' ? `Minimum ${i.min_stock}` : 'Edit'}</span></button>`;
    return head('Catalogue', 'What people can request.', open('item', '', 'Add to catalogue', 'p')) + `<div class="cols">${section('Equipment', rows(items.filter(i => i.kind === 'equipment'), draw, empty('No equipment types')))}${section('Access', rows(items.filter(i => i.kind === 'access'), draw, empty('No systems yet', 'Add shared drives, licences or mailboxes.')))}</div>`;
  },
  async 'it-labels'() {
    const list = await api('/assets?' + query());
    return head('Print labels', `${plural(list.rows.length, 'label')}, 63.5 by 33.9 mm. Set the print scale to 100%.`, '<button class="btn" data-a="go" data-v="assets">Back</button><button class="btn p" data-a="print">Print</button>') + `<div class="sheet">${list.rows.map(a => `<div><b>${E(a.tag)}</b><br>${E(a.model)}${barcode(a.tag)}</div>`).join('')}</div>`;
  },
  'it-kit': myKit,
  async 'manager-home'() {
    const [list, team] = await Promise.all([api('/requests?scope=team'), api('/people?scope=team')]), waiting = list.filter(r => r.status === 'manager');
    return head(waiting.length ? `${plural(waiting.length, 'request')} to approve` : 'You are up to date', 'Approved requests go straight to IT. The person sees your answer either way.') + rows(waiting, r => requestRow(r, decideButtons(r)), empty('Nothing to approve', 'New requests from your team appear here.'))
      + section('Starting or leaving in your team', rows(team.filter(inProgress), personRow, empty('No one starting or leaving')));
  },
  async 'manager-people'() { return head('My team', 'See the kit and access each person has.') + rows(await api('/people?scope=team'), personRow, empty('No one reports to you yet')); },
  async 'manager-history'() { return head('Request history', 'Everything your team has asked for.') + rows(await api('/requests?scope=team'), r => requestRow(r), empty('No requests yet')); },
  'manager-kit': myKit,
  'staff-home': myKit,
  async 'staff-requests'() { return head('My requests', 'Follow each one from your manager to IT.', newRequest) + rows(await api('/requests?scope=mine'), r => requestRow(r), empty('No requests yet', 'Ask for equipment or access.')); },
};

async function assetList() {
  const r = await api('/assets?' + query()), pages = Math.ceil(r.total / r.size);
  return `<div class="head" style="margin-bottom:10px"><p class="m" style="margin:0">${plural(r.total, 'item')}</p>${r.total ? `<div class="foot"><button class="btn" data-a="go" data-v="labels">Print labels</button><a class="btn" style="text-decoration:none" href="/api/assets.csv?${query()}" download>Download CSV</a></div>` : ''}</div>`
    + rows(r.rows, assetRow, empty('No match', 'Try a different tag or person, or clear the filters.'))
    + (pages > 1 ? `<div class="pages"><button class="btn" data-a="page" data-v="-1" ${filter.page ? '' : 'disabled'}>Previous</button><span>Page ${filter.page + 1} of ${pages}</span><button class="btn" data-a="page" data-v="1" ${filter.page + 1 < pages ? '' : 'disabled'}>Next</button></div>` : '');
}
const loadItems = async () => { items = await api('/items'); };
const equipment = () => items.filter(i => i.kind === 'equipment').map(i => [i.id, i.name]);

// ---------- Dialogs. Each returns a title, the body and what happens on submit ----------
const stockPicker = async itemId => { const list = await api('/stock/' + itemId); return list.length ? field('Which one?', select('assetId', list.map(a => [a.id, `${a.tag}, ${a.model}`]))) : ''; };
const noStock = '<div class="empty"><b>None in stock</b><span class="m">Add one to the register, or return one first.</span></div><div class="foot"><button type="button" class="btn" data-a="close">Close</button></div>';
const showPassword = (title, password) => show({ title, body: `<p>Give this temporary password to the person. Kitroom will ask them to change it, and it will not be shown again.</p><p class="code">${E(password)}</p><div class="foot"><button type="button" class="btn p" data-a="close">Done</button></div>` });

const DIALOGS = {
  async newrequest() {
    await loadItems();
    const people = isIt() ? (await api('/people')).filter(p => p.active) : null;
    const group = (kind, text) => `<optgroup label="${text}">${options(items.filter(i => i.kind === kind).map(i => [i.id, i.name]))}</optgroup>`;
    return { title: 'New request', body: field('What do you need?', `<select id="f-itemId" name="itemId">${group('equipment', 'Equipment')}${group('access', 'Access')}</select>`) + (people ? field('Who is it for?', select('userId', people.map(p => [p.id, p.name]), me.id)) : '') + field('Why do you need it?', '<textarea id="f-reason" name="reason" rows="3" maxlength="500"></textarea>', me.manager && !people ? `${E(me.manager)} reads this before approving.` : '') + actions('Send request'),
      submit: async f => { await api('/requests', { itemId: +f.itemId, userId: f.userId ? +f.userId : null, reason: f.reason }); return 'Request sent'; } };
  },
  async decline(id) { const r = await api('/requests/' + id); return { title: `Decline ${r.item.toLowerCase()}`, body: field(`Reason for ${E(r.person)}`, '<textarea id="f-note" name="note" rows="3" maxlength="500"></textarea>') + actions('Decline request', 'd'), submit: async f => { await api(`/requests/${id}/decline`, f); return 'Request declined'; } }; },
  async fulfil(id) {
    const r = await api('/requests/' + id), access = r.kind === 'access', picker = access ? '' : await stockPicker(r.item_id);
    return { title: access ? 'Give access' : 'Assign kit', body: `<p>${E(r.item)} for <b>${E(r.person)}</b></p>` + (access ? '<p class="m">Add the person to the right group first, then confirm here.</p>' : picker && picker + field('Due back', input('dueBack', `type="date" min="${iso(1)}"`), 'Only for a loan. Leave empty to keep.')) + (access || picker ? actions(access ? 'Give access' : 'Assign kit') : noStock),
      submit: async f => { await api(`/requests/${id}/fulfil`, { assetId: f.assetId ? +f.assetId : null, dueBack: f.dueBack || null }); return access ? 'Access given' : 'Kit assigned'; } };
  },
  async request(id) {
    const r = await api('/requests/' + id), [text, look] = REQUEST[r.status];
    return { title: `Request ${r.id}`, body: `<div><h3>${E(r.item)} for ${E(r.person)}</h3><p>${E(r.reason)}</p></div><p class="st ${look}">${text}${r.status === 'manager' && r.manager ? `, ${E(r.manager)}` : ''}</p>${r.note ? `<div class="empty"><b>Manager's note</b><span>${E(r.note)}</span></div>` : ''}
      <ul class="say">${r.thread.map(t => t.comment ? `<li class="c"><b>${E(t.who)}</b><span>${E(t.text)}</span><small>${stamp(t.at)}</small></li>` : `<li><small>${E(t.text)}${t.who ? ', ' + E(t.who) : ''}, ${stamp(t.at)}</small></li>`).join('')}</ul>
      ${field('Add a message', '<textarea id="f-body" name="body" rows="2" maxlength="1000"></textarea>')}<p class="err" role="alert"></p><div class="foot">${r.user_id === me.id && ['manager', 'it'].includes(r.status) ? `<button type="button" class="btn d" data-a="cancel" data-v="${id}">Cancel request</button>` : ''}<button class="btn p">Send message</button></div>`,
      submit: async f => { await api(`/requests/${id}/comments`, f); await openDialog('request', id); return { keep: 'Message sent' }; } };
  },
  async asset(id) {
    const a = await api('/assets/' + id), act = (k, t, look = '') => `<button type="button" class="btn ${look}" data-a="asset" data-v="${id}" data-d="${k}">${t}</button>`;
    return { title: a.model, body: label(a).replace(/^<button[^>]*>/, '<div class="label">').replace(/<\/button>$/, '</div>')
      + `<dl><dt>Status</dt><dd class="st ${STATUS[a.status][1]}">${STATUS[a.status][0]}</dd><dt>With</dt><dd>${a.owner ? E(a.owner) : 'No one'}</dd>${a.due_back ? `<dt>Due back</dt><dd class="${a.overdue ? 'st bad' : ''}">${fmt(a.due_back)}</dd>` : ''}<dt>Bought</dt><dd>${fmt(a.bought)}${isIt() ? ', ' + money(a.cost) : ''}</dd><dt>Warranty</dt><dd>${a.warranty_days < 0 ? 'Ended' : 'Until'} ${fmt(a.warranty)}</dd></dl>`
      + (isIt() ? `<p class="err" role="alert"></p><div class="foot">${a.status === 'stock' ? open('assign', id, 'Assign', 'p') : ''}${a.status === 'assigned' ? act('return', 'Return to stock', 'p') : ''}${a.status === 'repair' ? act('return', 'Back from repair', 'p') : ''}${['stock', 'assigned'].includes(a.status) ? act('repair', 'Send for repair') : ''}${['stock', 'repair'].includes(a.status) ? open('retire', id, 'Retire', 'd') : ''}</div><div><h3>History</h3>${history(a.history)}</div>` : '')
      + (a.owner_id === me.id && /^https?:\/\//.test(session.helpdesk) ? `<a href="${E(session.helpdesk)}" target="_blank" rel="noopener">Report a problem with ${E(a.tag)}</a>` : '') };
  },
  async assign(id) { const [a, people] = await Promise.all([api('/assets/' + id), api('/people')]); return { title: 'Assign ' + a.tag, body: field('Who is it for?', select('userId', people.filter(p => p.active).map(p => [p.id, `${p.name}, ${p.team}`]))) + field('Due back', input('dueBack', `type="date" min="${iso(1)}"`), 'Only for a loan. Leave empty to keep.') + actions('Assign'), submit: async f => { await api(`/assets/${id}/assign`, { userId: +f.userId, dueBack: f.dueBack || null }); return a.tag + ' assigned'; } }; },
  async retire(id) { const a = await api('/assets/' + id); return { title: `Retire ${a.tag}?`, body: `<p>It leaves the register's active list and cannot be assigned again. Its history stays. Wipe any data before you recycle it.</p>` + actions('Retire asset', 'd'), submit: async () => { await api(`/assets/${id}/retire`, {}); return a.tag + ' retired'; } }; },
  async newasset() { await loadItems(); return { title: 'Add asset', body: field('Type', select('itemId', equipment())) + field('Make and model', input('model', 'maxlength="80" autocomplete="off"')) + field('Serial number', input('serial', 'maxlength="60" autocomplete="off"')) + field('Warranty ends', input('warranty', `type="date" value="${iso(0, 36)}"`)) + field('Cost in pounds', input('cost', 'type="number" min="0" step="0.01" inputmode="decimal"')) + actions('Add asset'), submit: async f => { const a = await api('/assets', { ...f, itemId: +f.itemId, cost: +f.cost || 0, warranty: f.warranty || null }); return a.tag + ' added'; } }; },
  import() { return { title: 'Import assets', body: field('Rows', '<textarea id="f-csv" name="csv" rows="8" placeholder="Laptop,Dell Latitude 5450,ABC1234,2029-03-31,890"></textarea>', 'Paste from a spreadsheet: type, model, serial, warranty date, cost. Tags are created for you.') + field('Or choose a CSV file', '<input id="f-file" type="file" accept=".csv,text/csv,text/plain">') + actions('Import'), submit: async f => { const r = await api('/assets/import', { csv: f.csv }); return plural(r.added, 'asset') + ' imported'; } }; },
  async person(id) {
    const p = await api('/people/' + id), can = t => t.side === 'it' ? isIt() : p.manager_id === me.id;
    return { title: p.name, body: `<p class="m">${E(p.job)}, ${E(p.team)}. ${p.leave_date ? 'Last day ' + fmt(p.leave_date) : (p.days >= 0 ? 'Starts ' : 'Started ') + fmt(p.start_date)}.${p.active ? '' : ' Account closed.'}</p><p class="err" role="alert"></p>
      ${p.tasks.length ? `<div><h3>${p.leave_date ? 'Leaver' : 'Starter'} checklist</h3>${p.tasks.map(t => `<button type="button" class="task ${t.done ? 'done' : ''}" ${can(t) ? '' : 'disabled'} data-a="tick" data-v="${t.id}" data-p="${id}" data-item="${t.action === 'assign' && !t.done ? t.item_id : ''}" data-done="${t.done}" aria-pressed="${t.done}"><i class="bx" style="font-style:normal">${t.done ? '✓' : ''}</i><span>${E(t.title)}</span><small>${t.side === 'it' ? 'IT' : 'Manager'}</small></button>`).join('')}${p.leave_date ? p.assets.map(a => `<button type="button" class="task" ${isIt() ? '' : 'disabled'} data-a="collect" data-v="${a.id}" data-p="${id}"><i class="bx"></i><span>Collect ${E(a.tag)}, ${E(a.model)}</span><small>IT</small></button>`).join('') : ''}</div>` : ''}
      <div><h3 style="margin-bottom:8px">Kit</h3>${rows(p.assets, assetRow, '<p class="m">Nothing assigned.</p>')}</div><div><h3>Access</h3><p>${p.access.length ? E(p.access.map(a => a.name).join(', ')) : '<span class="m">Standard account only.</span>'}</p></div>
      ${isIt() && p.active ? `<div class="foot">${session.demo ? '' : open('password', id, 'Reset password')}${p.leave_date || p.id === me.id ? '' : open('leaver', id, 'Start leaver process', 'd')}</div>` : ''}` };
  },
  async step(value) { const [task, itemId, person] = value.split(':'), picker = await stockPicker(itemId); return { title: 'Assign kit', body: picker ? picker + actions('Assign') : noStock, submit: async f => { await api('/tasks/' + task, { done: true, assetId: +f.assetId }); await openDialog('person', person); return { keep: 'Kit assigned' }; } }; },
  async leaver(id) { const p = await api('/people/' + id); return { title: `${p.name} is leaving`, body: `<p>This creates a checklist to close the account, remove access and collect ${plural(p.assets.length, 'item')}.</p>` + field('Last day', input('lastDay', `type="date" value="${iso(14)}"`)) + actions('Create checklist'), submit: async f => { await api(`/people/${id}/leaver`, { lastDay: f.lastDay || null }); await openDialog('person', id); return { keep: 'Checklist created' }; } }; },
  async password(id) { const p = await api('/people/' + id); return { title: `Reset password for ${p.name}?`, body: '<p>This signs them out everywhere and creates a temporary password.</p>' + actions('Reset password', 'd'), submit: async () => { const r = await api(`/people/${id}/password`, {}); showPassword('Password reset', r.password); return { keep: '' }; } }; },
  async starter() {
    await loadItems(); const managers = (await api('/people')).filter(p => p.active && p.role !== 'staff');
    return { title: 'Add starter', body: field('Full name', input('name', 'maxlength="80" autocomplete="off"')) + field('Work email', input('email', 'type="email" autocomplete="off"')) + field('Job title', input('job', 'maxlength="80" autocomplete="off"')) + field('Team', input('team', 'maxlength="60" autocomplete="off"')) + field('Manager', select('managerId', [...managers.map(p => [p.id, `${p.name}, ${p.team}`]), ['', 'No manager']])) + field('Role in Kitroom', select('role', [['staff', 'Staff: requests and own kit'], ['manager', 'Manager: also approves for their team'], ['it', 'IT: runs everything']])) + field('First day', input('start', `type="date" value="${iso(14)}"`))
      + `<fieldset><legend>Kit to prepare</legend>${equipment().map(([v, t], i) => `<label class="check"><input type="checkbox" id="f-kit${v}" name="kit" value="${v}" ${i === 0 ? 'checked' : ''}>${E(t)}</label>`).join('')}</fieldset>` + actions('Add starter'),
      submit: async (f, form) => { const r = await api('/people', { ...f, managerId: f.managerId ? +f.managerId : null, start: f.start || null, kit: form.getAll('kit').map(Number) }); if (session.demo) return 'Starter added'; showPassword(`${f.name} added`, r.password); return { keep: 'Starter added' }; } };
  },
  item(id) {
    const i = items.find(x => x.id === +id);
    return { title: i ? `Edit ${i.name}` : 'Add to catalogue', body: field('Name', input('name', `maxlength="60" autocomplete="off" value="${E(i?.name)}"`)) + (i ? '' : field('Kind', select('kind', [['equipment', 'Equipment'], ['access', 'Access']]))) + (i?.kind === 'access' ? '' : field('Minimum in stock', input('minStock', `type="number" min="0" max="1000" value="${i?.min_stock ?? 0}"`), 'Equipment only. The overview warns you below this.')) + actions(i ? 'Save changes' : 'Add to catalogue'),
      submit: async f => { await api('/items' + (i ? '/' + i.id : ''), { name: f.name, kind: f.kind ?? i.kind, minStock: +f.minStock || 0 }, i ? 'PUT' : 'POST'); return i ? 'Changes saved' : 'Added to catalogue'; } };
  },
  account() {
    return { title: me.name, body: `<p class="m">${E(me.email)}</p>` + (session.demo ? '<p>This is a demo account, so its password cannot be changed.</p><div class="foot"><button type="button" class="btn p" data-a="signout">Sign out or switch account</button></div>'
      : field('Current password', input('current', 'type="password" autocomplete="current-password"')) + field('New password', input('password', 'type="password" autocomplete="new-password" minlength="12"'), 'At least 12 characters. Changing it signs you out on other devices.') + '<p class="err" role="alert"></p><div class="foot"><button type="button" class="btn" data-a="signout">Sign out</button><button class="btn p">Change password</button></div>'),
      submit: async f => { await api('/password', f); await start(); return 'Password changed'; } };
  },
  reset() { return { title: 'Reset the demo?', body: '<p>This brings back the sample data for everyone using the demo, and signs you out.</p>' + actions('Reset demo', 'd'), submit: async () => { await api('/demo/reset', {}); await start(); return 'Demo reset'; } }; },
};

function show(d) {
  const dialog = $('dlg');
  dialog.querySelector('form')?.remove();
  dialog.insertAdjacentHTML('afterbegin', `<form novalidate><div class="dh"><h2 id="dt">${E(d.title)}</h2><button type="button" class="x" data-a="close" aria-label="Close">×</button></div>${d.body}</form>`);
  submit = d.submit;
  if (!dialog.open) dialog.showModal();
  dialog.scrollTop = 0;
}
async function openDialog(name, id) { show(await DIALOGS[name](id)); }
const closeDialog = () => $('dlg').close();

function toast(text) {
  if (!text) return;
  $('toast').innerHTML = `<span style="padding:9px 8px 9px 0">${E(text)}</span>`;
  ($('dlg').open ? $('dlg') : document.body).append($('toast'));
  $('toast').hidden = false;
  clearTimeout(undoTimer);
  undoTimer = setTimeout(() => { $('toast').hidden = true; }, 6000);
}

/** Runs something that talks to the server and shows any error where the person is looking. */
async function attempt(work) {
  try { await work(); } catch (e) {
    if (e.status === 401) { if ($('dlg').open) closeDialog(); await start(); return; }
    if (!e.status && !(e instanceof Error && e.name === 'Error')) console.error(e);
    const box = $('dlg').open && $('dlg').querySelector('.err');
    if (box) { box.textContent = e.message; box.scrollIntoView({ block: 'nearest' }); } else toast(e.message);
  }
}

// ---------- Moving around ----------
const view = () => location.hash.slice(1) || 'home';
let drawing = 0;
async function draw() {
  if (!me) return;
  const turn = ++drawing, page = PAGES[`${me.role}-${view()}`] ?? PAGES[`${me.role}-home`], current = NAV[me.role].some(([v]) => v === view()) ? view() : me.role === 'it' ? (view() === 'labels' ? 'assets' : 'more') : 'home';
  $('main').setAttribute('aria-busy', 'true');
  try {
    const [html, counts] = await Promise.all([page(), api('/counts')]);
    if (turn !== drawing) return;
    $('main').innerHTML = html;
    const badge = v => me.role === 'it' && v === 'requests' ? counts.it : me.role === 'manager' && v === 'home' ? counts.approvals : 0;
    $('nav').innerHTML = NAV[me.role].map(([v, t]) => `<button data-a="go" data-v="${v}" ${current === v ? 'aria-current="page"' : ''}>${t}${badge(v) ? `<em>${badge(v)}</em>` : ''}</button>`).join('');
  } catch (e) {
    if (turn !== drawing) return;
    if (e.status === 401) return start();
    $('main').innerHTML = `${head('This page did not load', E(e.message))}<div><button class="btn p" data-a="reload">Try again</button></div>`;
  } finally { if (turn === drawing) $('main').removeAttribute('aria-busy'); }
}

function signIn() {
  // Clear the last person's page so the next one never sees it.
  $('main').innerHTML = ''; $('nav').innerHTML = ''; $('toast').hidden = true;
  Object.assign(filter, { q: '', type: '', status: '', page: 0 });
  $('app').hidden = true; $('sign').hidden = false;
  $('sign').className = 'sign';
  const demo = (role, name, text) => `<button class="btn" data-a="demo" data-v="${role}">${name}<br><span class="hint">${text}</span></button>`;
  $('sign').innerHTML = `<div class="art"><div class="brand"><i aria-hidden="true"><b></b><b></b><b></b><b></b></i>Kitroom</div><h1>Every laptop, login and leaver in one place</h1><div class="tagbig"><span class="tag">LF-1001</span><br>Dell Latitude 5450${barcode('LF-1001')}</div></div>
    <div class="box">${session.demo ? `<div class="demo"><h2>Try the demo</h2><p class="m">Larkfield is a made-up company. Pick who to be.</p>${demo('it', 'Dan, IT support', 'Assign kit, run starters and leavers')}${demo('manager', 'Tom, finance manager', 'Approve or decline his team’s requests')}${demo('staff', 'Aisha, finance assistant', 'See her kit and ask for more')}<button class="btn" data-a="resetnow">Reset demo data</button></div>`
      : `<form id="login" style="display:grid;gap:18px" novalidate><h2>Sign in</h2>${field('Work email', input('email', 'type="email" autocomplete="username"'))}${field('Password', input('password', 'type="password" autocomplete="current-password"'))}<p class="err" role="alert" id="signerr"></p><button class="btn p">Sign in</button><p class="m">Forgotten your password? Ask IT to reset it.</p></form>`}</div>`;
}

async function start() {
  try { session = await api('/session'); } catch (e) { $('sign').hidden = false; $('sign').innerHTML = `<main>${head('Kitroom is not available', E(e.message))}<div><button class="btn p" data-a="restart">Try again</button></div></main>`; return; }
  me = session.user;
  if (!me) return signIn();
  if (me.must_change) { $('sign').hidden = false; $('app').hidden = true; $('sign').className = ''; $('sign').innerHTML = `<main>${head('Choose your own password', 'Your temporary password only works once.')}</main>`; return openDialog('account'); }
  $('sign').hidden = true; $('app').hidden = false; $('foot').hidden = !session.demo;
  $('who').innerHTML = `${E(me.name)}<small>${{ it: 'IT', manager: 'Manager', staff: 'Staff' }[me.role]}</small>`;
  await draw();
}

const ACTIONS = {
  go: v => { if (view() === v) return draw(); location.hash = v; },
  open: (v, b) => openDialog(b.dataset.d, v),
  close: closeDialog, reload: draw, restart: start,
  account: () => openDialog('account'), reset: () => openDialog('reset'), print: () => window.print(),
  async approve(id) { await api(`/requests/${id}/approve`, {}); toast('Approved and sent to IT'); await draw(); },
  async cancel(id) { await api(`/requests/${id}/cancel`, {}); closeDialog(); toast('Request cancelled'); await draw(); },
  async asset(id, b) { await api(`/assets/${id}/${b.dataset.d}`, {}); await openDialog('asset', id); toast(b.dataset.d === 'repair' ? 'Sent for repair' : 'Back in stock'); await draw(); },
  async collect(id, b) { await api(`/assets/${id}/return`, {}); await openDialog('person', b.dataset.p); toast('Collected and back in stock'); await draw(); },
  async tick(id, b) { if (b.dataset.item) return openDialog('step', `${id}:${b.dataset.item}:${b.dataset.p}`); await api('/tasks/' + id, { done: b.dataset.done !== 'true' }); await openDialog('person', b.dataset.p); await draw(); },
  async page(step) { filter.page += +step; $('list').innerHTML = await assetList(); $('list').scrollIntoView({ block: 'start' }); },
  async older(id, b) { const list = await api('/events?before=' + id); $('events').insertAdjacentHTML('beforeend', history(list)); if (list.length < 50) b.remove(); else b.dataset.v = list.at(-1).id; },
  async signout() { await api('/logout', {}); if ($('dlg').open) closeDialog(); location.hash = ''; await start(); },
  async demo(role) { await api('/demo/login', { role }); location.hash = ''; await start(); },
  async resetnow() { await api('/demo/reset', {}); toast('Demo reset'); },
};

document.addEventListener('click', e => { const b = e.target.closest('[data-a]'); if (b && ACTIONS[b.dataset.a]) attempt(() => ACTIONS[b.dataset.a](b.dataset.v, b)); });
document.addEventListener('submit', e => {
  e.preventDefault();
  const form = new FormData(e.target), values = Object.fromEntries(form), button = e.target.querySelector('button.btn:not([type=button])');
  if (button?.disabled) return;
  if (button) button.disabled = true;
  const done = () => { if (button) button.disabled = false; };
  if (e.target.id === 'login') return api('/login', values).then(start).catch(x => { $('signerr').textContent = x.message; }).finally(done);
  attempt(async () => {
    const result = await submit?.(values, form);
    if (typeof result === 'string') { closeDialog(); toast(result); } else toast(result?.keep);
    if (!$('app').hidden) await draw();
  }).finally(done);
});
let typing;
document.addEventListener('input', e => {
  const key = { q: 'q', ftype: 'type', fstatus: 'status' }[e.target.id];
  if (!key) return;
  filter[key] = e.target.value; filter.page = 0;
  clearTimeout(typing);
  typing = setTimeout(() => attempt(async () => { const q = query(), html = await assetList(); if (q === query() && $('list')) $('list').innerHTML = html; }), key === 'q' ? 200 : 0);
});
document.addEventListener('change', async e => { if (e.target.id === 'f-file' && e.target.files[0]) $('f-csv').value = await e.target.files[0].text(); });
$('dlg').addEventListener('close', () => { document.body.append($('toast')); submit = null; if (me?.must_change) signIn(); });
$('dlg').addEventListener('click', e => { if (e.target === $('dlg') && !me?.must_change) closeDialog(); });
addEventListener('hashchange', () => { draw(); scrollTo(0, 0); });
start();
