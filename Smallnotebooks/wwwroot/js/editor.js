const id = new URLSearchParams(location.search).get('id');
let nb, pageIdx = 0, mode = 'off'; // off | draw | erase
let pen = { color: '#1e3a8a', size: 3 };
const sheet = document.getElementById('sheet'), layer = document.getElementById('layer'),
  wrap = document.getElementById('sheetWrap'), desk = document.querySelector('.desk'),
  canvas = document.getElementById('draw'), ctx = canvas.getContext('2d');
const SHEET_W = 794, SHEET_MIN_H = 1123, MAX_SHEET_H = 24000, BASELINE_PAD = 6;
let zoom = 1, canvasPageId = null, lastRange = null, activeInk = null;
let readyToGrow = false, growLock = false, lastScrollY = 0, persistTimer = null, drawingDirty = false, pageHasInk = false;
let persistRunning = false, persistPending = false;
canvas.style.pointerEvents = 'none';

const saveStateEl = document.getElementById('saveState');
const saveStateText = document.getElementById('saveStateText');
function setSaveState(state) {
  if (!saveStateEl || !saveStateText) return;
  saveStateEl.classList.toggle('saving', state === 'saving');
  saveStateEl.classList.toggle('error', state === 'error');
  saveStateText.textContent = (window.t || (k => k))('editor.' + (state === 'error' ? 'saveError' : state));
}

(async () => {
  await Store.load();
  nb = Store.get(id); if (!nb) { location.href = '/'; return; }
  document.getElementById('backLink').href = nb.folderId ? '/?folder=' + encodeURIComponent(nb.folderId) : '/';
  const s = await Store.getSettings(); if (s.pen) pen = s.pen;
  if (!pen.size) pen.size = window.innerWidth <= 460 ? 5 : 3;
  document.getElementById('penColor').value = pen.color;
  sheet.className = 'sheet ' + nb.paper;
  document.getElementById('nbTitle').textContent = nb.name;
  renderPage();
  setTimeout(() => { readyToGrow = true; }, 900);
})();

function paperRule() { return nb && nb.paper === 'grid' ? 24 : 32; }
function defaultInkSize() { return window.innerWidth <= 460 ? 28 : 20; }

function fitZoom(){
  const cs = getComputedStyle(desk);
  const paddingX = parseFloat(cs.paddingLeft) + parseFloat(cs.paddingRight);
  const avail = Math.max(120, desk.clientWidth - paddingX - 2);
  if (window.innerWidth <= 700) {
    // mobile: the sheet fills the desk width (CSS width: 100%), no JS scaling
    zoom = 1;
    wrap.style.transform = 'none';
    wrap.style.width = '100%';
    wrap.style.height = 'auto';
    return;
  }
  zoom = Math.min(1, avail / SHEET_W);
  wrap.style.transform = `scale(${zoom})`;
  // keep the layout box in sync with the visually scaled sheet
  wrap.style.width = (SHEET_W * zoom) + 'px';
  wrap.style.height = (sheet.offsetHeight * zoom) + 'px';
}
function fitCanvas(forceReset = false){
  if (!page()) return;
  fitZoom();
  const w = sheet.clientWidth, h = sheet.clientHeight;
  const samePage = canvasPageId === page().id;
  if (!forceReset && samePage && canvas.width === w && canvas.height === h) return;

  let snapshot = null;
  if (!forceReset && samePage && canvas.width > 0 && canvas.height > 0) {
    snapshot = document.createElement('canvas');
    snapshot.width = canvas.width; snapshot.height = canvas.height;
    snapshot.getContext('2d').drawImage(canvas, 0, 0);
  }

  canvas.width = w; canvas.height = h;
  ctx.clearRect(0, 0, w, h);
  ctx.globalCompositeOperation = 'source-over';
  if (snapshot) ctx.drawImage(snapshot, 0, 0);
  else loadDraw();
  canvasPageId = page().id;
}
function page(){ return nb.pages[pageIdx]; }
async function persist(){
  if (persistRunning) { persistPending = true; return; }
  persistRunning = true;
  setSaveState('saving');
  try {
    nb.updated = Date.now();
    const ok = await Store.upsert(nb);
    setSaveState(ok ? 'saved' : 'error');
  }
  finally {
    persistRunning = false;
    if (persistPending) { persistPending = false; schedulePersist(); }
  }
}
function schedulePersist(){
  setSaveState('saving');
  clearTimeout(persistTimer);
  persistTimer = setTimeout(() => persist(), 450);
}
function pageHeight(){ return Math.max(SHEET_MIN_H, page()?.height || SHEET_MIN_H); }
function applyPageHeight(){
  if (!page()) return;
  sheet.style.minHeight = pageHeight() + 'px';
}
function setPageHeight(height){
  if (!page()) return false;
  const rule = paperRule();
  const current = Math.max(pageHeight(), sheet.offsetHeight || 0, SHEET_MIN_H);
  const target = Math.min(MAX_SHEET_H, Math.max(current, Math.ceil(height / rule) * rule));
  if (target <= current) return false;
  sheet.style.minHeight = target + 'px';
  page().height = target;
  fitCanvas();
  return true;
}
function ensurePageHeight(){
  if (!page()) return;
  let bottom = 0;
  layer.querySelectorAll('.block').forEach(el => {
    bottom = Math.max(bottom, el.offsetTop + el.offsetHeight);
  });
  if (bottom > 0) setPageHeight(bottom + paperRule() * 3);
}
function saveBlocks(){
  if (!page()) return;
  page().blocks = [...layer.querySelectorAll('.block')].map(el => {
    const body = el.querySelector('.body');
    const isText = el.dataset.type === 'text';
    return {
      id: el.dataset.id,
      type: el.dataset.type,
      x: el.offsetLeft,
      y: el.offsetTop,
      w: el.offsetWidth,
      c: isText ? rgbToHex(body.style.color) || pen.color : undefined,
      fs: isText ? (+el.dataset.fs || parseFloat(getComputedStyle(body).fontSize) || 20) : undefined,
      html: body.innerHTML
    };
  });
  if (drawingDirty) {
    page().drawing = pageHasInk ? canvas.toDataURL('image/webp', 0.9) : null;
    drawingDirty = false;
  }
  page().height = Math.max(pageHeight(), sheet.offsetHeight || 0);
  ensurePageHeight();
  persist();
}
function rgbToHex(c){ if(!c)return null; if(c[0]==='#')return c; const m=c.match(/\d+/g); if(!m||m.length<3)return null;
  return '#'+m.slice(0,3).map(v=>(+v).toString(16).padStart(2,'0')).join(''); }
// ── write directly on paper: double-click / double-tap on empty paper ──
function writeAt(x,y){
  if(mode!=='off')return;
  const el=addBlockToDOM({type:'text',x:Math.max(0,x-8),y:snapY(y-16),c:pen.color,fs:defaultInkSize()});
  saveBlocks();
  const ed=el.querySelector('.body'); activeInk=ed; ed.focus();
  // place caret inside
  const r=document.createRange(); r.selectNodeContents(ed); r.collapse(false);
  const s=getSelection(); s.removeAllRanges(); s.addRange(r);
  lastRange=r.cloneRange();
}
sheet.addEventListener('dblclick',e=>{
  if(e.target.closest('.block'))return; // inside existing block → ignore
  const p=client(e); writeAt(p.x,p.y);
});
let lastTap=0;
sheet.addEventListener('touchend',e=>{
  if(mode!=='off')return;
  if(e.target.closest('.block'))return;
  const now=Date.now();
  if(now-lastTap<350){ const p=client({touches:e.changedTouches}); writeAt(p.x,p.y); lastTap=0; }
  else lastTap=now;
});
function renderBar(){
  const bar = document.getElementById('pagesBar'); bar.innerHTML='';
  nb.pages.forEach((p,i)=>{ const b=document.createElement('button'); b.textContent=(window.t ? window.t('editor.pageShort') : 'Page')+' '+(i+1); if(i===pageIdx)b.classList.add('active');
    b.onclick=()=>{saveBlocks(); pageIdx=i; renderPage();}; bar.appendChild(b); });
}
function renderPage(){
  if (!page()) return;
  renderBar();
  layer.innerHTML='';
  pageHasInk = !!page().drawing;
  drawingDirty = false;
  applyPageHeight();
  fitCanvas(true);
  page().blocks.forEach(addBlockToDOM);
  const shownPageId = page().id;
  setTimeout(() => { if (page() && page().id === shownPageId) ensurePageHeight(); }, 200);
  updateFontSizeSelect();
  updateFormatState();
}
function addBlockToDOM(b){
  const el=document.createElement('div'); el.className='block'; el.dataset.id=b.id||Store.uid(); el.dataset.type=b.type||'text';
  el.style.left=(b.x??60)+'px'; el.style.top=(b.y??60)+'px';
  if(b.w && el.dataset.type!=='text') el.style.width=b.w+'px';

  let inner = b.html;
  if (inner == null) {
    inner = el.dataset.type==='code' ? '<pre contenteditable>// C# code\nConsole.WriteLine("hi");</pre>'
      : el.dataset.type==='table' ? '<table border=1 contenteditable><tr><td>A</td><td>B</td></tr></table>'
      : '';
  } else if (el.dataset.type==='text') {
    // Legacy blocks wrapped text in an extra contenteditable <div> (two line boxes).
    if (/^<div contenteditable(?:="true")?><\/div>$/i.test(inner)) inner = '';
    inner = inner.replace(/<div contenteditable(?:="true")?>/gi, '<div>')
                 .replace(/<div contenteditable(?:="true")?\/>/gi, '');
  }

  el.innerHTML=`<span class="move">⠿</span><button class="del">×</button><div class="body">${inner}</div>`;
  const body=el.querySelector('.body');
  if(el.dataset.type==='text'){
    el.classList.add('ink-block');
    body.setAttribute('contenteditable','true');
    body.classList.add('ink');
    // ink color = pen color at creation, stored per block
    body.style.color=b.c||pen.color;
    if (b.fs) body.style.fontSize = b.fs + 'px';
    el.dataset.fs = b.fs || 20;
  }
  el.querySelector('.del').onclick=()=>{el.remove();saveBlocks();};
  body.oninput=saveBlocks;
  drag(el); layer.appendChild(el); return el;
}
function drag(el){
  const h=el.querySelector('.move');
  const start=e=>{
    e.preventDefault();
    const p=client(e);
    const sx=p.x-el.offsetLeft, sy=p.y-el.offsetTop;
    const mv=ev=>{ev.preventDefault(); const q=client(ev); el.style.left=q.x-sx+'px'; el.style.top=q.y-sy+'px';};
    const up=()=>{removeEventListener('mousemove',mv);removeEventListener('mouseup',up);removeEventListener('touchmove',mv);removeEventListener('touchend',up);saveBlocks();};
    addEventListener('mousemove',mv); addEventListener('mouseup',up);
    addEventListener('touchmove',mv,{passive:false}); addEventListener('touchend',up);
  };
  h.onmousedown=start; h.ontouchstart=start;
}
// ruling step must match the paper period in editor.css (lined 32px / grid 24px)
const snapY = y => { const r = paperRule(); return Math.round((y - BASELINE_PAD) / r) * r + BASELINE_PAD; };
// client coords in sheet px (derived from the actually rendered size, so it
// stays correct whether or not a CSS/JS transform is applied)
function client(e){
  const t=e.touches?e.touches[0]:e;
  const r=sheet.getBoundingClientRect();
  const sx = sheet.offsetWidth ? r.width / sheet.offsetWidth : 1;
  const sy = sheet.offsetHeight ? r.height / sheet.offsetHeight : 1;
  return {x:(t.clientX-r.left)/sx, y:(t.clientY-r.top)/sy};
}
document.querySelectorAll('[data-add]').forEach(b=>b.onclick=()=>{
  const rawY=80+layer.children.length*40;
  addBlockToDOM({type:b.dataset.add,x:80,y:b.dataset.add==='text'?snapY(rawY):rawY,fs:defaultInkSize()});
  saveBlocks(); ensurePageHeight();
});
document.getElementById('btnPage').onclick=async()=>{saveBlocks(); nb.pages.push({id:Store.uid(),blocks:[],height:SHEET_MIN_H}); pageIdx=nb.pages.length-1; await persist(); renderPage();};
document.getElementById('btnPdf').onclick=exportCurrentPagePdf;
// draw / erase
const btnDraw=document.getElementById('btnDraw'), btnErase=document.getElementById('btnErase');
function setMode(m){ mode=m;
  const active = m!=='off'; canvas.style.pointerEvents=active?'auto':'none'; canvas.style.zIndex=active?5:0;
  btnDraw.classList.toggle('on',m==='draw'); btnErase.classList.toggle('on',m==='erase');
}
btnDraw.onclick=()=>setMode(mode==='draw'?'off':'draw');
btnErase.onclick=()=>setMode(mode==='erase'?'off':'erase');
document.getElementById('penColor').oninput=e=>{
  pen.color=e.target.value; Store.saveSettings({pen});
  // recolor the text line being edited / last selected one
  if(activeInk && document.contains(activeInk)){ activeInk.style.color=pen.color; saveBlocks(); }
};
// remember last text line the user touched, so the color picker recolors it
function rememberSelection() {
  const sel = window.getSelection();
  if (!sel || !sel.rangeCount) return;
  const r = sel.getRangeAt(0);
  if (layer.contains(r.commonAncestorContainer)) lastRange = r.cloneRange();
}
function updateFontSizeSelect() {
  const select = document.getElementById('fontSize');
  if (!select) return;
  if (!activeInk || !document.contains(activeInk)) { select.value = ''; return; }
  const size = Math.round(parseFloat(getComputedStyle(activeInk).fontSize));
  select.value = [...select.options].some(o => o.value === String(size)) ? String(size) : '';
}
function updateFormatState() {
  const has = activeInk && document.contains(activeInk);
  const sel = window.getSelection();
  const inInk = has && sel && sel.rangeCount && activeInk.contains(sel.getRangeAt(0).commonAncestorContainer);
  [['btnBold', 'bold'], ['btnItalic', 'italic'], ['btnUnderline', 'underline']].forEach(([btnId, cmd]) => {
    const btn = document.getElementById(btnId);
    if (btn) btn.classList.toggle('on', !!(inInk && document.queryCommandState(cmd)));
  });
}
document.addEventListener('selectionchange', () => {
  const sel = window.getSelection();
  if (!sel || !sel.rangeCount) return;
  const r = sel.getRangeAt(0);
  if (!layer.contains(r.commonAncestorContainer)) return;
  lastRange = r.cloneRange();
  const node = r.commonAncestorContainer;
  const elt = node.nodeType === 1 ? node : node.parentElement;
  const body = elt && elt.closest ? elt.closest('.body.ink') : null;
  if (body) activeInk = body;
  updateFormatState();
  updateFontSizeSelect();
});
layer.addEventListener('focusin',e=>{
  const b=e.target.closest('.body.ink');
  if(b){ activeInk=b; rememberSelection();
    // show its current color in the picker
    const hex=rgbToHex(b.style.color); if(hex) document.getElementById('penColor').value=hex;
    updateFontSizeSelect(); updateFormatState();
  }
});
layer.addEventListener('click',e=>{
  const b=e.target.closest('.body.ink'); if(b){ activeInk=b; updateFontSizeSelect(); updateFormatState(); }
});

// ── rich-text formatting (bold / italic / underline / font size) ──
function focusActive() {
  if (!activeInk || !document.contains(activeInk)) return false;
  activeInk.focus({ preventScroll: true });
  const sel = window.getSelection();
  if (lastRange && sel && activeInk.contains(lastRange.commonAncestorContainer)) {
    sel.removeAllRanges(); sel.addRange(lastRange);
  }
  return true;
}
function execFormat(cmd) {
  if (!focusActive()) return;
  document.execCommand('styleWithCSS', false, false);
  document.execCommand(cmd, false, null);
  updateFormatState();
  saveBlocks();
}
function clearFormat() {
  if (!focusActive()) return;
  const sel = window.getSelection();
  const hasSelection = sel && sel.rangeCount && !sel.isCollapsed;
  if (hasSelection) {
    document.execCommand('styleWithCSS', false, false);
    document.execCommand('removeFormat', false, null);
  } else if (activeInk) {
    activeInk.querySelectorAll('b,strong,i,em,u').forEach(el => el.replaceWith(...el.childNodes));
    activeInk.querySelectorAll('[style]').forEach(el => {
      ['font-size', 'line-height', 'font-weight', 'font-style', 'text-decoration'].forEach(p => el.style.removeProperty(p));
      if (!el.style.cssText.trim()) el.removeAttribute('style');
    });
    activeInk.removeAttribute('style');
    activeInk.style.color = pen.color;
    const block = activeInk.closest('.block');
    if (block) block.dataset.fs = '20';
  }
  updateFontSizeSelect();
  updateFormatState();
  saveBlocks();
}
function applyFontSize(px) {
  if (!focusActive()) return;
  const sel = window.getSelection();
  const hasSelection = sel && sel.rangeCount && !sel.isCollapsed && activeInk &&
    sel.anchorNode && sel.focusNode && activeInk.contains(sel.anchorNode) && activeInk.contains(sel.focusNode);

  if (!hasSelection) {
    if (activeInk) {
      activeInk.style.fontSize = px + 'px';
      const block = activeInk.closest('.block');
      if (block) block.dataset.fs = px;
    }
    updateFontSizeSelect();
    saveBlocks();
    return;
  }

  // Use the browser's battle-tested range splitter, then replace its <font size=7>
  // marker with an exact pixel-size span (keeps bold/italic/links intact).
  document.execCommand('styleWithCSS', false, false);
  document.execCommand('fontSize', false, '7');
  const markers = [...activeInk.querySelectorAll('font[size="7"], [style*="xxx-large"]')].filter(m => m.isConnected);
  const created = [];
  markers.forEach(marker => {
    const span = document.createElement('span');
    span.style.fontSize = px + 'px';
    while (marker.firstChild) span.appendChild(marker.firstChild);
    marker.replaceWith(span);
    span.querySelectorAll('[style]').forEach(child => {
      child.style.removeProperty('font-size');
      child.style.removeProperty('line-height');
      if (!child.style.cssText.trim()) child.removeAttribute('style');
    });
    created.push(span);
  });

  if (created.length) {
    const r = document.createRange();
    r.setStart(created[0], 0);
    const lastSpan = created[created.length - 1];
    r.setEnd(lastSpan, lastSpan.childNodes.length);
    sel.removeAllRanges(); sel.addRange(r);
    lastRange = r.cloneRange();
  } else if (activeInk) {
    activeInk.style.fontSize = px + 'px';
  }
  updateFontSizeSelect();
  saveBlocks();
}
[['btnBold', 'bold'], ['btnItalic', 'italic'], ['btnUnderline', 'underline']].forEach(([btnId, cmd]) => {
  const btn = document.getElementById(btnId);
  if (!btn) return;
  btn.addEventListener('mousedown', e => e.preventDefault());
  btn.addEventListener('click', () => execFormat(cmd));
});
const normalBtn = document.getElementById('btnNormal');
if (normalBtn) {
  normalBtn.addEventListener('mousedown', e => e.preventDefault());
  normalBtn.addEventListener('click', clearFormat);
}
const fontSelect = document.getElementById('fontSize');
if (fontSelect) {
  fontSelect.addEventListener('mousedown', rememberSelection);
  fontSelect.addEventListener('change', () => {
    const px = parseInt(fontSelect.value, 10);
    if (px) applyFontSize(px);
  });
}
document.getElementById('btnClearDraw').onclick=()=>{ctx.clearRect(0,0,canvas.width,canvas.height);pageHasInk=false;drawingDirty=true;saveBlocks();};
let down=false,last=null;
function strokeStart(e){ if(mode==='off')return; e.preventDefault(); down=true; last=pos(e); dot(last); if(mode==='draw')pageHasInk=true; }
function strokeMove(e){ if(!down||mode==='off')return; e.preventDefault(); const p=pos(e);
  ctx.globalCompositeOperation = mode==='erase' ? 'destination-out' : 'source-over';
  ctx.strokeStyle=pen.color; ctx.lineWidth=mode==='erase'?pen.size*4:pen.size; ctx.lineCap='round'; ctx.lineJoin='round';
  ctx.beginPath(); ctx.moveTo(last.x,last.y); ctx.lineTo(p.x,p.y); ctx.stroke(); last=p; }
function strokeEnd(){ if(down){down=false;last=null;drawingDirty=true;saveBlocks();} }
canvas.onmousedown=strokeStart; canvas.onmousemove=strokeMove;
canvas.ontouchstart=strokeStart; canvas.ontouchmove=strokeMove; canvas.ontouchend=strokeEnd;
addEventListener('mouseup',strokeEnd);
function pos(e){const r=canvas.getBoundingClientRect();const t=e.touches?e.touches[0]:e;
  // canvas is inside scaled sheet: map to canvas pixels
  return {x:(t.clientX-r.left)*(canvas.width/r.width), y:(t.clientY-r.top)*(canvas.height/r.height)};}
function dot(p){ if(mode==='erase')return; ctx.fillStyle=pen.color; ctx.beginPath();ctx.arc(p.x,p.y,pen.size/2,0,7);ctx.fill(); }
function loadDraw(){
  const p=page(); if(!p) return;
  ctx.clearRect(0,0,canvas.width,canvas.height);
  ctx.globalCompositeOperation='source-over';
  if(!p.drawing) return;
  const img=new Image();
  img.onload=()=>{ if(page()===p && canvasPageId===p.id) ctx.drawImage(img,0,0); };
  img.src=p.drawing;
}
async function canvasBlob(c, quality){
  let blob = await new Promise(resolve => c.toBlob(resolve, 'image/webp', quality));
  if (!blob) blob = await new Promise(resolve => c.toBlob(resolve, 'image/png'));
  return blob;
}
// ── current notebook page → paginated PDF (client-side, no server load) ──
const PDF_MAX_PAGES = 50;
let exportingPdf = false;

async function waitForPdfImages(root){
  const timeout = new Promise(resolve => setTimeout(resolve, 6000));
  await Promise.all([...root.querySelectorAll('img')].map(img => img.complete
    ? Promise.resolve()
    : Promise.race([
        new Promise(resolve => {
          img.addEventListener('load', resolve, {once:true});
          img.addEventListener('error', resolve, {once:true});
        }),
        timeout
      ])));
}

function pdfFileName(){
  const base = String(nb?.name || 'notebook').replace(/[\\/:*?"<>|]+/g, '_').trim() || 'notebook';
  return `${base}-page-${pageIdx + 1}.pdf`;
}

async function exportCurrentPagePdf(){
  if (exportingPdf) return;
  const btn = document.getElementById('btnPdf');
  const pdfLabel = document.getElementById('btnPdfLabel');
  if (!window.html2canvas || !window.jspdf?.jsPDF) { alert(tStore('err.pdfExport')); return; }

  exportingPdf = true;
  const label = pdfLabel ? pdfLabel.textContent : '';
  if (btn) btn.disabled = true;
  if (pdfLabel) pdfLabel.textContent = '…';

  try {
    saveBlocks();
    if (document.fonts?.ready) await document.fonts.ready;
    await waitForPdfImages(sheet);

    const contentH = Math.max(sheet.offsetHeight, pageHeight());
    const sheetW = sheet.offsetWidth || SHEET_W;
    const rule = paperRule();
    // Slice on a paper-rule boundary, close to the A4 aspect ratio.
    const sliceH = Math.max(rule, Math.floor((sheetW * 297 / 210) / rule) * rule);
    const pages = Math.ceil(contentH / sliceH);
    if (pages > PDF_MAX_PAGES) { alert(tStore('err.pdfPageLimit')); return; }

    const { jsPDF } = window.jspdf;
    const pdf = new jsPDF({ orientation: 'portrait', unit: 'mm', format: 'a4', compress: true });
    const absTop = sheet.getBoundingClientRect().top + window.scrollY;

    for (let i = 0; i < pages; i++) {
      const offsetY = i * sliceH;
      const height = Math.min(sliceH, contentH - offsetY);

      const canvas = await window.html2canvas(sheet, {
        x: 0,
        y: offsetY,
        width: sheetW,
        height,
        windowWidth: Math.max(window.innerWidth, sheetW + 64),
        windowHeight: Math.max(absTop + contentH + 64, window.innerHeight),
        scrollX: 0,
        scrollY: 0,
        scale: 2,
        backgroundColor: '#fffdf7',
        logging: false,
        onclone: doc => {
          const cloned = doc.getElementById('sheet');
          if (cloned) cloned.classList.add('pdf-export');
          const wrapEl = doc.getElementById('sheetWrap');
          if (wrapEl) wrapEl.style.transform = 'none';
        }
      });

      if (i > 0) pdf.addPage();
      const data = canvas.toDataURL('image/jpeg', 0.92);
      pdf.addImage(data, 'JPEG', 0, 0, 210, height * 210 / sheetW, undefined, 'FAST');
      canvas.width = 1;
      canvas.height = 1;
    }

    pdf.save(pdfFileName());
  } catch (err) {
    console.error(err);
    alert(tStore('err.pdfExport'));
  } finally {
    exportingPdf = false;
    if (btn) btn.disabled = false;
    if (pdfLabel) pdfLabel.textContent = label;
  }
}

document.getElementById('pdfFile').onchange=async e=>{
  const f=e.target.files[0]; if(!f)return;
  try {
    const buf=await f.arrayBuffer(); const pdf=await pdfjsLib.getDocument({data:buf}).promise;
    if(pdf.numPages>500){ alert(tStore('err.pdfTooMany')); return; }
    saveBlocks();
    for(let i=1;i<=pdf.numPages;i++){
      const pg=await pdf.getPage(i); const vp=pg.getViewport({scale:1.35});
      const c=document.createElement('canvas'); c.width=Math.ceil(vp.width); c.height=Math.ceil(vp.height);
      await pg.render({canvasContext:c.getContext('2d'),viewport:vp}).promise;
      const blob=await canvasBlob(c,.8);
      if(!blob) throw new Error(tStore('err.pdfRender'));
      const uploaded=await Store.uploadBlob(blob);
      nb.pages.push({id:Store.uid(),height:SHEET_MIN_H,blocks:[{id:Store.uid(),type:'img',x:40,y:40,w:660,html:`<img src="${uploaded.url}" alt=""/>`}]});
      pg.cleanup(); c.width=1; c.height=1;
    }
    pageIdx=nb.pages.length-1; await persist(); renderPage();
  } catch(err) {
    alert(err.message || tStore('err.pdfRender'));
  } finally {
    e.target.value='';
  }
};
addEventListener('resize',()=>fitCanvas());
addEventListener('orientationchange',()=>setTimeout(()=>fitCanvas(),300));

// Endless paper: when the reader reaches the bottom, add another ruled screenful.
addEventListener('scroll',()=>{
  const y=window.scrollY;
  if(!readyToGrow || growLock || y<=lastScrollY){ lastScrollY=y; return; }
  lastScrollY=y;
  if(y+window.innerHeight < document.documentElement.scrollHeight-220) return;
  growLock=true;
  if(setPageHeight((page()?.height || sheet.offsetHeight) + 760)) schedulePersist();
  setTimeout(()=>{ growLock=false; },250);
},{passive:true});
