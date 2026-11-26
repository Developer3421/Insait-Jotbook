const grid = document.getElementById('grid');
const foldersEl = document.getElementById('folders');
const search = document.getElementById('search');
const crumbs = document.getElementById('crumbs');
const params = new URLSearchParams(location.search);
const currentFolderId = params.get('folder') || null;
const APP_LANG = window.APP_LANG || 'uk';
const tr = window.t || (key => key);
const dateLocale = APP_LANG === 'en' ? 'en-GB' : 'uk-UA';
let paperFilter = 'all';
const labels = { lined: tr('paper.lined'), grid: tr('paper.grid'), blank: tr('paper.blank') };

const iconFolder = '📁';
const iconChevron = '›';
const iconTrash = '🗑️';

let expandedFolders = new Set();
function treeKey() { return 'insait-tree:' + (Store.user?.id || 'anon'); }
function loadTreeState() {
  try { expandedFolders = new Set(JSON.parse(localStorage.getItem(treeKey()) || '[]')); }
  catch { expandedFolders = new Set(); }
  if (currentFolderId) Store.folderPath(currentFolderId).forEach(f => expandedFolders.add(f.id));
}
function saveTreeState() {
  try { localStorage.setItem(treeKey(), JSON.stringify([...expandedFolders])); } catch {}
}
function treeNode(folder, depth) {
  const children = Store.childFolders(folder.id);
  const open = expandedFolders.has(folder.id);
  const active = folder.id === currentFolderId;
  const pad = 8 + depth * 14;
  return `<div class="tree-node">
    <div class="tree-item${active ? ' active' : ''}" style="padding-left:${pad}px">
      <button type="button" class="tree-toggle${children.length ? (open ? ' open' : '') : ' leaf'}" data-tree-toggle="${encodeURIComponent(folder.id)}" tabindex="-1" aria-hidden="true">${iconChevron}</button>
      <span class="tree-icon">${iconFolder}</span>
      <a class="tree-label" href="/?folder=${encodeURIComponent(folder.id)}" title="${escapeHtml(folder.name)}">${escapeHtml(folder.name)}</a>
    </div>
    ${open ? children.map(c => treeNode(c, depth + 1)).join('') : ''}
  </div>`;
}
function renderTree() {
  const host = document.getElementById('sideTree');
  if (!host) return;
  const roots = Store.childFolders(null);
  host.innerHTML = roots.length
    ? roots.map(f => treeNode(f, 0)).join('')
    : `<p class="tree-empty">${escapeHtml(tr('index.treeEmpty'))}</p>`;
}

function currentFolder() { return currentFolderId ? Store.folder(currentFolderId) : null; }
function folderName() { return currentFolder()?.name || tr('common.home'); }

function escapeHtml(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function formatBytes(bytes) {
  if (!bytes) return '0 ' + tr('unit.b');
  const units = ['unit.b', 'unit.kb', 'unit.mb', 'unit.gb', 'unit.tb'];
  let value = bytes, i = 0;
  while (value >= 1024 && i < units.length - 1) { value /= 1024; i++; }
  return (value >= 10 || i === 0 ? value.toFixed(0) : value.toFixed(1)) + ' ' + tr(units[i]);
}
function plural(n, base) {
  if (APP_LANG === 'en') return tr(base + (n === 1 ? '.one' : '.many'));
  const mod10 = n % 10, mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return tr(base + '.one');
  if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return tr(base + '.few');
  return tr(base + '.many');
}

function renderCrumbs() {
  const parts = [];
  if (!currentFolderId) {
    parts.push('<span class="crumb current">🏠 ' + escapeHtml(tr('common.home')) + '</span>');
  } else {
    parts.push('<a class="crumb" href="/">🏠 ' + escapeHtml(tr('common.home')) + '</a>');
    const path = Store.folderPath(currentFolderId);
    path.forEach((folder, index) => {
      parts.push('<span class="crumb-sep">›</span>');
      const isLast = index === path.length - 1;
      parts.push(isLast
        ? `<span class="crumb current">📁 ${escapeHtml(folder.name)}</span>`
        : `<a class="crumb" href="/?folder=${encodeURIComponent(folder.id)}">📁 ${escapeHtml(folder.name)}</a>`);
    });
  }
  crumbs.innerHTML = parts.join('');
}

function updateStorage() {
  const user = Store.user;
  if (!user) return;
  const quota = user.quotaBytes || 0;
  const used = user.usedBytes || 0;
  document.getElementById('stUser').textContent = (user.displayName || user.userName) + ' • ' + user.userName;
  document.getElementById('stStorage').textContent = formatBytes(used) + ' / ' + formatBytes(quota);
  const quotaEl = document.getElementById('stQuota');
  if (quotaEl) quotaEl.textContent = tr('index.quota') + ': ' + formatBytes(quota) + ' · ' + tr('index.quotaFree') + ': ' + formatBytes(Math.max(0, quota - used));
  const pct = quota > 0 ? Math.min(100, (used / quota) * 100) : 0;
  const meter = document.getElementById('stMeter');
  meter.style.width = pct.toFixed(2) + '%';
  meter.classList.toggle('warn', pct >= 80);
}

function render(filter = '') {
  const q = filter.trim().toLowerCase();
  const folders = Store.childFolders(currentFolderId)
    .filter(f => !q || f.name.toLowerCase().includes(q));
  const notebooks = Store.notebooksIn(currentFolderId)
    .filter(n => paperFilter === 'all' || n.paper === paperFilter)
    .filter(n => !q || (n.name + JSON.stringify(n.pages || [])).toLowerCase().includes(q));

  const all = Store.all();
  document.getElementById('stFolders').textContent = Store.folders.length;
  document.getElementById('stCount').textContent = all.length;
  document.getElementById('stPages').textContent = all.reduce((s, n) => s + (n.pages || []).length, 0);

  document.getElementById('folderCount').textContent = folders.length;
  document.getElementById('folderEmpty').hidden = folders.length > 0 || q.length > 0;
  foldersEl.innerHTML = folders.map(f => {
    const sub = Store.childFolders(f.id).length;
    const nb = Store.notebooksIn(f.id).length;
    return `
      <article class="fcard" data-folder="${encodeURIComponent(f.id)}" tabindex="0" role="link" aria-label="${escapeHtml(tr('index.openFolderAria', { name: f.name }))}">
        <div class="fcard-icon">${iconFolder}</div>
        <div class="fcard-body">
          <h3>${escapeHtml(f.name)}</h3>
          <small>${sub} ${plural(sub, 'folder')} · ${nb} ${plural(nb, 'notebook')}</small>
        </div>
        <button class="icon-btn" data-del-folder="${encodeURIComponent(f.id)}" title="${escapeHtml(tr('index.deleteFolderTitle'))}" aria-label="${escapeHtml(tr('index.deleteFolderTitle'))}">${iconTrash}</button>
      </article>`;
  }).join('');

  foldersEl.querySelectorAll('[data-folder]').forEach(el => {
    const go = () => { location.href = '/?folder=' + encodeURIComponent(el.dataset.folder); };
    el.onclick = e => { if (!e.target.closest('[data-del-folder]')) go(); };
    el.onkeydown = e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); go(); } };
  });
  foldersEl.querySelectorAll('[data-del-folder]').forEach(btn => {
    btn.onclick = async e => {
      e.stopPropagation();
      if (!confirm(tr('index.confirmDeleteFolder'))) return;
      await Store.removeFolder(decodeURIComponent(btn.dataset.delFolder));
      await Store.load();
      render(search.value);
    };
  });

  document.getElementById('nbCount').textContent = notebooks.length;
  document.getElementById('emptyHint').hidden = notebooks.length > 0 || folders.length > 0;
  grid.innerHTML = notebooks.map(n => `
    <article class="ncard">
      <div class="cover ${n.paper}"><span class="badge">${labels[n.paper] || n.paper}</span><span class="pages">${(n.pages || []).length} ${tr('index.pagesShort')}</span></div>
      <div class="body">
        <h3>${escapeHtml(n.name)}</h3>
        <small>${tr('index.updatedPrefix')} ${new Date(n.updated).toLocaleDateString(dateLocale)}</small>
        <div class="row">
          <a class="btn-open" href="/Notebook?id=${encodeURIComponent(n.id)}${n.folderId ? '&folder=' + encodeURIComponent(n.folderId) : ''}">${tr('index.open')}</a>
          <button class="icon-btn" data-del="${encodeURIComponent(n.id)}" title="${escapeHtml(tr('common.delete'))}" aria-label="${escapeHtml(tr('common.delete'))}">${iconTrash}</button>
        </div>
      </div>
    </article>`).join('') + `
    <button type="button" class="create-card" data-create-notebook>
      <span class="create-plus">+</span>
      <span>${escapeHtml(tr('index.newNotebookLabel'))}</span>
    </button>`;

  document.querySelectorAll('[data-create-notebook]').forEach(b => b.onclick = openNotebookDialog);
  grid.querySelectorAll('[data-del]').forEach(b => b.onclick = async e => {
    e.stopPropagation();
    if (!confirm(tr('index.confirmDeleteNotebook'))) return;
    await Store.remove(decodeURIComponent(b.dataset.del));
    await Store.load();
    render(search.value);
  });

  renderTree();
  updateStorage();
}

function openNotebookDialog() {
  document.getElementById('dlgWhere').textContent = folderName();
  document.getElementById('dlg').showModal();
  document.getElementById('nbName').focus();
}
document.getElementById('btnNew').onclick = openNotebookDialog;
document.getElementById('sideNew').onclick = openNotebookDialog;

document.getElementById('dlgCreate').onclick = async e => {
  e.preventDefault();
  const nameInput = document.getElementById('nbName');
  const name = nameInput.value.trim();
  if (!name) { nameInput.reportValidity(); return; }
  const paper = document.getElementById('nbPaper').value;
  const nb = { id: Store.uid(), name, paper, folderId: currentFolderId, updated: Date.now(), pages: [{ id: Store.uid(), blocks: [] }] };
  try {
    await Store.createNotebook(nb);
    location.href = '/Notebook?id=' + encodeURIComponent(nb.id) + (nb.folderId ? '&folder=' + encodeURIComponent(nb.folderId) : '');
  } catch (err) {
    alert(err.message);
  }
};

function openFolderDialog() {
  document.getElementById('dlgFolderWhere').textContent = folderName();
  document.getElementById('dlgFolder').showModal();
  document.getElementById('folderName').focus();
}
document.getElementById('btnNewFolder').onclick = openFolderDialog;
document.getElementById('sideNewFolder').onclick = openFolderDialog;

document.getElementById('sideTree').addEventListener('click', e => {
  const toggle = e.target.closest('[data-tree-toggle]');
  if (!toggle) return;
  const folderId = decodeURIComponent(toggle.dataset.treeToggle);
  if (expandedFolders.has(folderId)) expandedFolders.delete(folderId);
  else expandedFolders.add(folderId);
  saveTreeState();
  renderTree();
});

document.getElementById('menuToggle').onclick = () => document.getElementById('appShell').classList.add('nav-open');
document.getElementById('sideClose').onclick = () => document.getElementById('appShell').classList.remove('nav-open');
document.getElementById('sideOverlay').onclick = () => document.getElementById('appShell').classList.remove('nav-open');

document.getElementById('dlgFolderCreate').onclick = async e => {
  e.preventDefault();
  const nameInput = document.getElementById('folderName');
  const name = nameInput.value.trim();
  if (!name) { nameInput.reportValidity(); return; }
  try {
    const folder = await Store.createFolder(name, currentFolderId);
    document.getElementById('dlgFolder').close();
    location.href = '/?folder=' + encodeURIComponent(folder.id);
  } catch (err) {
    alert(err.message);
  }
};

search.oninput = () => render(search.value);
document.querySelectorAll('#filter button').forEach(b => b.onclick = () => {
  document.querySelectorAll('#filter button').forEach(x => x.classList.remove('active'));
  b.classList.add('active');
  paperFilter = b.dataset.f;
  render(search.value);
});

(async () => {
  await Store.load();
  if (currentFolderId && !Store.folder(currentFolderId)) { location.href = '/'; return; }
  loadTreeState();
  renderCrumbs();
  render();
})();
