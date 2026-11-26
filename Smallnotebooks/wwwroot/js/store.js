// LiteDB-backed store (server) with localStorage fallback.
// Notebooks are scoped to the signed-in user; folders form an arbitrary tree.
const tStore = window.t || (key => key);
const Store = {
  keyBase: 'insait-v2',
  user: null,
  folders: [],
  cache: [],

  async load() {
    try {
      const [meRes, foldersRes, notebooksRes] = await Promise.all([
        fetch('/api/me'),
        fetch('/api/folders'),
        fetch('/api/notebooks')
      ]);
      if (!meRes.ok || !foldersRes.ok || !notebooksRes.ok) throw new Error('unauthorized');
      this.user = await meRes.json();
      this.folders = await foldersRes.json();
      const docs = await notebooksRes.json();
      this.cache = docs.map(d => {
        try {
          const o = JSON.parse(d.json || '{}');
          o.id = d.id;
          o.name = d.name;
          o.paper = d.paper;
          o.updated = d.updated;
          o.folderId = d.folderId || null;
          return o;
        } catch { return null; }
      }).filter(Boolean);
      this.persistLocal();
    } catch {
      try {
        const raw = JSON.parse(localStorage.getItem(this.localKey()) || '{}');
        this.user = raw.user || null;
        this.folders = raw.folders || [];
        this.cache = raw.notebooks || [];
      } catch { this.user = null; this.folders = []; this.cache = []; }
    }
    return this.cache;
  },

  localKey() { return this.keyBase + ':' + (this.user?.id || 'anon'); },
  persistLocal() {
    try { localStorage.setItem(this.localKey(), JSON.stringify({ user: this.user, folders: this.folders, notebooks: this.cache })); } catch {}
  },
  all() { return this.cache; },
  get(id) { return this.cache.find(n => n.id === id); },
  folder(id) { return this.folders.find(f => f.id === id); },
  childFolders(parentId) { return this.folders.filter(f => (f.parentId || null) === (parentId || null)); },
  notebooksIn(folderId) { return this.cache.filter(n => (n.folderId || null) === (folderId || null)); },
  folderPath(folderId) {
    const path = [];
    const seen = new Set();
    let cur = folderId ? this.folder(folderId) : null;
    while (cur && !seen.has(cur.id)) {
      path.unshift(cur);
      seen.add(cur.id);
      cur = cur.parentId ? this.folder(cur.parentId) : null;
    }
    return path;
  },

  async uploadBlob(blob) {
    const r = await fetch('/api/files', {
      method: 'POST',
      headers: { 'Content-Type': blob.type || 'application/octet-stream' },
      body: blob
    });
    if (!r.ok) throw new Error(await this.errorText(r, tStore('err.upload')));
    return r.json();
  },

  async uploadDataUrl(dataUrl) {
    this._uploads = this._uploads || new Map();
    if (this._uploads.has(dataUrl)) return this._uploads.get(dataUrl);

    const pending = (async () => {
      const blob = await (await fetch(dataUrl)).blob();
      return this.uploadBlob(blob);
    })();

    this._uploads.set(dataUrl, pending);
    try { return await pending; }
    finally { this._uploads.delete(dataUrl); }
  },

  // Old notebooks embedded images as base64 data URLs. Upload them once and
  // replace the payload with a stable /api/files/{id} URL before saving.
  async ensureUploaded(nb) {
    for (const page of nb.pages || []) {
      if (typeof page.drawing === 'string' && page.drawing.startsWith('data:image/')) {
        const source = page.drawing;
        const uploaded = await this.uploadDataUrl(source);
        if (page.drawing === source) page.drawing = uploaded.url;
      }
      for (const block of page.blocks || []) {
        if (typeof block.html === 'string' && block.html.includes('data:image/')) {
          const source = block.html;
          const html = await this.replaceInlineImages(source);
          if (block.html === source) block.html = html;
        }
      }
    }
  },

  async replaceInlineImages(html) {
    const re = /data:image\/(?:png|jpe?g|webp);base64,[A-Za-z0-9+/=]+/gi;
    const matches = [...html.matchAll(re)];
    if (!matches.length) return html;
    let out = '', last = 0;
    for (const match of matches) {
      out += html.slice(last, match.index);
      out += (await this.uploadDataUrl(match[0])).url;
      last = match.index + match[0].length;
    }
    return out + html.slice(last);
  },

  async createNotebook(nb) {
    nb.updated = Date.now();
    await this.ensureUploaded(nb);
    const doc = {
      id: nb.id,
      folderId: nb.folderId || null,
      name: nb.name,
      paper: nb.paper,
      updated: nb.updated,
      json: JSON.stringify({ pages: nb.pages || [] })
    };
    const r = await fetch('/api/notebooks', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(doc)
    });
    if (!r.ok) throw new Error(await this.errorText(r, tStore('err.createNotebook')));
    const saved = await r.json();
    nb.id = saved.id;
    nb.folderId = saved.folderId || null;
    this.cache.push(nb);
    this.persistLocal();
    return nb;
  },

  async upsert(nb) {
    nb.updated = Date.now();
    try {
      await this.ensureUploaded(nb);
    } catch (err) {
      this.warn(err.message || tStore('err.upload'));
      return false;
    }

    const i = this.cache.findIndex(n => n.id === nb.id);
    if (i >= 0) this.cache[i] = nb;
    this.persistLocal();

    try {
      const doc = {
        id: nb.id,
        folderId: nb.folderId || null,
        name: nb.name,
        paper: nb.paper,
        updated: nb.updated,
        json: JSON.stringify({ pages: nb.pages })
      };
      const r = await fetch('/api/notebooks/' + encodeURIComponent(nb.id), {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(doc)
      });
      if (!r.ok) { this.warn(await this.errorText(r, tStore('err.saveNotebook'))); return false; }
      return true;
    } catch { return false; }
  },

  async remove(id) {
    this.cache = this.cache.filter(n => n.id !== id);
    this.persistLocal();
    try { await fetch('/api/notebooks/' + encodeURIComponent(id), { method: 'DELETE' }); } catch {}
  },

  async createFolder(name, parentId) {
    const r = await fetch('/api/folders', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, parentId: parentId || null })
    });
    if (!r.ok) throw new Error(await this.errorText(r, tStore('err.createFolder')));
    const folder = await r.json();
    this.folders.push(folder);
    this.persistLocal();
    return folder;
  },

  async removeFolder(id) {
    const ids = new Set([id]);
    let changed = true;
    while (changed) {
      changed = false;
      this.folders.forEach(f => {
        if (f.parentId && ids.has(f.parentId) && !ids.has(f.id)) { ids.add(f.id); changed = true; }
      });
    }
    this.folders = this.folders.filter(f => !ids.has(f.id));
    this.cache = this.cache.filter(n => !ids.has(n.folderId));
    this.persistLocal();
    try { await fetch('/api/folders/' + encodeURIComponent(id), { method: 'DELETE' }); } catch {}
  },

  async getSettings() {
    try { const r = await fetch('/api/settings/ui'); const j = await r.json(); return JSON.parse(j.json); }
    catch { try { return JSON.parse(localStorage.getItem('insait-settings') || '{}'); } catch { return {}; } }
  },
  async saveSettings(s) {
    localStorage.setItem('insait-settings', JSON.stringify(s));
    try { await fetch('/api/settings/ui', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ json: JSON.stringify(s) }) }); } catch {}
  },

  async errorText(res, fallback) {
    try { const j = await res.json(); return j.error || fallback; } catch { return fallback; }
  },
  warn(msg) {
    console.warn(msg);
    if (this._lastWarn === msg) return;
    this._lastWarn = msg;
    alert(msg);
  },

  uid: () => Math.random().toString(36).slice(2, 9)
};
