// styles-independent helpers
function showToast(kind, text){
  const c = document.getElementById('toasts');
  if(!c) return;
  const base = 'rounded-lg shadow-lg px-4 py-3 text-sm text-white transform transition-all duration-300 opacity-0 -translate-y-2';
  const color = kind==='success'?'bg-[#006e6a]':kind==='warn'?'bg-[#ef7d00]':'bg-[#e42313]';
  const el = document.createElement('div');
  el.className = `${base} ${color}`; el.textContent=text; c.appendChild(el);
  requestAnimationFrame(()=>{el.classList.remove('opacity-0','-translate-y-2');el.classList.add('opacity-100','translate-y-0');});
  setTimeout(()=>{el.classList.remove('opacity-100','translate-y-0');el.classList.add('opacity-0','-translate-y-2');setTimeout(()=>el.remove(),300);},3000);
}

function statusBadge(status){
  const base='inline-flex items-center rounded-full border px-2 py-0.5 text-xs text-white';
  const s=(status||'').toLowerCase();
  const sn = s.normalize('NFD').replace(/[\u0300-\u036f]/g,'');
  // Swap colors between "Enviado" and "Recebido JEEP"
  if (s.includes('recebido') && s.includes('jeep'))
    return `<span class="${base} bg-[#006e6a] border-[#006e6a]">${status}</span>`; // now success green
  if (sn.includes('nao impressa') || s.includes('erro') || s.includes('falha'))
    return `<span class="${base} bg-[#e42313] border-[#e42313]">${status}</span>`; // danger red
  if (s.includes('enviado'))
    return `<span class="${base} bg-[#243782] border-[#243782]">${status}</span>`; // now brand blue
  if (s.includes('pendente'))
    return `<span class="${base} bg-[#ef7d00] border-[#ef7d00]">${status}</span>`; // warning orange
  return `<span class="${base} bg-slate-500 border-slate-500">${status||''}</span>`;
}

function formatDate(x){ if(!x) return ''; const d=new Date(x); if(isNaN(d)) return x; return d.toLocaleString(); }

function setBtnLoading(btn, loading){
  if (loading){
    if (!btn.dataset.original){ btn.dataset.original = btn.innerHTML; }
    btn.innerHTML = `<span class=\"inline-flex items-center gap-2\"><svg class=\"animate-spin h-4 w-4 text-white\" viewBox=\"0 0 24 24\" aria-hidden=\"true\"><circle class=\"opacity-25\" cx=\"12\" cy=\"12\" r=\"10\" stroke=\"currentColor\" stroke-width=\"4\" fill=\"none\"></circle><path class=\"opacity-75\" fill=\"currentColor\" d=\"M4 12a8 8 0 018-8v4a4 4 0 00-4 4H4z\"></path></svg><span class=\"sr-only\">Processando...</span></span>`;
    btn.classList.add('cursor-wait');
  } else {
    if (btn.dataset.original){ btn.innerHTML = btn.dataset.original; }
    btn.classList.remove('cursor-wait');
  }
}

// Scan module
function initScan(){
  const input = document.getElementById('scan-td');
  const btn = document.getElementById('scan-send');
  const clearBtn = document.getElementById('scan-clear');
  const msg = document.getElementById('scan-msg');

  function triggerChamadasRefresh(){
    if (window.Chamadas && typeof window.Chamadas.reload === 'function') window.Chamadas.reload();
    else try { document.dispatchEvent(new Event('chamadas:reload')); } catch {}
  }

  async function send(){
    const td = (input.value || '').trim();
    if (!td){ showToast('error','Informe o TD.'); input.focus(); return; }
    btn.disabled = true; btn.classList.add('opacity-60');
    try {
      const res = await fetch('/api/labels/send', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ td }) });
      if (!res.ok) throw new Error('Falha ao enviar');
      const data = await res.json();
      if (data.total === 0) {
        showToast('error', 'TD n\u00E3o encontrado.');
      } else if (data.pending > 0 && data.updated > 0) {
        showToast('success', 'TD atualizado para Enviado.');
      } else if (data.pending === 0) {
        if (data.already > 0) showToast('warn', 'Este TD j\u00E1 est\u00E1 com status Enviado.');
        else showToast('warn', 'Nada a atualizar para este TD.');
      } else {
        showToast('warn', 'Nada a atualizar para este TD.');
      }
      // sempre atualizar a lista após resposta
      triggerChamadasRefresh();
    } catch (e) {
      showToast('error', e.message || 'Erro ao enviar');
    } finally {
      btn.disabled = false; btn.classList.remove('opacity-60');
      input.value = ''; input.focus();
    }
  }

  btn.addEventListener('click', send);
  input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); send(); } });
  clearBtn.addEventListener('click', () => { input.value=''; input.focus(); });
}

// Chamadas module
function initChamadas(){
  const rows = document.getElementById('ch-rows');
  const pager = document.getElementById('ch-pager');
  const search = document.getElementById('ch-search');
  const targets = document.getElementById('ch-targets');
  const statusSel = document.getElementById('ch-status');
  const disegnoTxt = document.getElementById('ch-disegno');
  const exportBtn = document.getElementById('ch-export');
  const dateStart = document.getElementById('ch-date-start');
  const dateEnd = document.getElementById('ch-date-end');
  let lastData = [];
  let page = 1;
  const pageSize = 20;
  let refreshTimer = null;

  function toDateInputValue(dt){
    const t = new Date(dt.getTime() - dt.getTimezoneOffset()*60000);
    return t.toISOString().slice(0,10);
  }
  function ensureDefaultDateRange(){
    if (!dateStart || !dateEnd) return;
    if (!dateStart.value && !dateEnd.value){
      const end = new Date();
      const start = new Date(end); start.setDate(end.getDate() - 7);
      dateStart.value = toDateInputValue(start);
      dateEnd.value = toDateInputValue(end);
    }
  }

  function buildPager(total){
    pager.innerHTML = '';
    const pages = Math.max(1, Math.ceil(total / pageSize));
    if (page > pages) page = pages;

    const btnClass = 'min-w-9 h-9 px-3 inline-flex items-center justify-center rounded-lg border text-sm transition-colors';
    const btnBase = 'border-slate-300 dark:border-slate-700 text-slate-700 dark:text-slate-200 hover:bg-slate-100 dark:hover:bg-slate-800';
    const btnPrimary = 'border-[#243782] bg-[#243782] text-white hover:bg-[#243782]/90';

    function addBtn(label, targetPage, disabled, active){
      const b = document.createElement('button');
      b.className = `${btnClass} ${active ? btnPrimary : btnBase} ${disabled ? 'opacity-50 cursor-not-allowed' : ''}`;
      b.textContent = label;
      b.disabled = !!disabled;
      b.addEventListener('click', () => { if (!disabled){ page = targetPage; render(lastData); }});
      pager.appendChild(b);
    }

    // Prev
    addBtn('Anterior', Math.max(1, page-1), page===1, false);

    // Numeric (responsive window)
    const windowSize = 5; // show up to 5 numbers
    let start = Math.max(1, page - Math.floor(windowSize/2));
    let end = Math.min(pages, start + windowSize - 1);
    if (end - start + 1 < windowSize){ start = Math.max(1, end - windowSize + 1); }

    for (let i=start;i<=end;i++) addBtn(String(i), i, false, i===page);

    // Next
    addBtn('Pr\u00F3xima', Math.min(pages, page+1), page===pages, false);
  }

  function parseDateOnly(val){ if (!val) return null; const d = new Date(val + 'T00:00:00'); return isNaN(d) ? null : d; }

  function applyFilters(data){
    const q=(search.value||'').toLowerCase();
    const company=targets.value||''; // company filter
    const status=statusSel ? (statusSel.value||'') : '';
    const disegno=disegnoTxt ? (disegnoTxt.value||'').toLowerCase() : '';
    return data
      .filter(r => (!company || (r.CompanyName || '').toString() === company))
      .filter(r => (!status || (r.STATUS || '') === status))
      .filter(r => (!disegno || ((r.DISEGNO || '').toLowerCase().includes(disegno))))
      .filter(r => JSON.stringify(r).toLowerCase().includes(q));
  }

  function cell(v){ return `<td class=\"px-3 py-2 text-center\">${v ?? ''}</td>`; }

  function render(data){
    const filtered = applyFilters(data);

    const pages = Math.max(1, Math.ceil(filtered.length / pageSize));
    if (page > pages) page = pages;

    const startIndex = (page - 1) * pageSize;
    const slice = filtered.slice(startIndex, startIndex + pageSize);

    rows.innerHTML='';
    slice.forEach(r => {
      const tr=document.createElement('tr');
      tr.className='hover:bg-slate-50/60 dark:hover:bg-slate-800/60';
      tr.innerHTML = `
        ${cell(formatDate(r.DT_RICHIESTA))}
        ${cell(r.CompanyName)}
        ${cell(r.TD)}
        ${cell(r.DISEGNO)}
        ${cell(r.PDU)}
        ${cell(r.MDR)}
        ${cell(r.QTA)}
        <td class=\"px-3 py-2 text-center align-middle\">${statusBadge(r.STATUS)}</td>
        <td class=\"px-3 py-2 text-center\"><button class=\"px-3 py-1.5 rounded-lg bg-[#243782] hover:bg-[#243782]/90 text-white inline-flex items-center justify-center mx-auto\" data-idmsg=\"${r.ID_MSG ?? ''}\" data-td=\"${r.TD}\">Reimprimir</button></td>`;
      rows.appendChild(tr);
    });

    buildPager(filtered.length);
  }

  function populateTargets(data){
    const companies = new Set();
    const statuses = new Set();
    data.forEach(r => { if (r.CompanyName) companies.add(r.CompanyName); if (r.STATUS) statuses.add(r.STATUS); });
    const currentC = targets.value; const currentS = statusSel ? statusSel.value : '';
    targets.innerHTML = '<option value="">Todas as Empresas</option>' + Array.from(companies).sort().map(t => `<option value=\"${t}\">${t}</option>`).join('');
    if (statusSel) statusSel.innerHTML = '<option value="">Todos os Status</option>' + Array.from(statuses).sort().map(s => `<option value=\"${s}\">${s}</option>`).join('');
    if ([...companies].includes(currentC)) targets.value = currentC; else targets.value = '';
    if (statusSel) statusSel.value = ([...statuses].includes(currentS) ? currentS : '');
  }

  function exportToExcel(){
    const rows = lastData.map(r => ({
      DT_RICHIESTA: r.DT_RICHIESTA ? new Date(r.DT_RICHIESTA).toLocaleString() : '',
      SENDER: r.SENDER || '',
      TARGET: r.TARGET || '',
      Empresa: r.CompanyName || '',
      ID_MSG: r.ID_MSG || '',
      TD: r.TD || '',
      DISEGNO: r.DISEGNO || '',
      PDU: r.PDU || '',
      GDD: r.GDD || '',
      DT_EVASIONE: r.DT_EVASIONE ? new Date(r.DT_EVASIONE).toLocaleString() : '',
      MDR: r.MDR || '',
      QTA: r.QTA ?? '',
      AREA_COMP: r.AREA_COMP || '',
      RECEIPT_DATE: r.RECEIPT_DATE ? new Date(r.RECEIPT_DATE).toLocaleString() : '',
      MESSAGE_TYPE: r.MESSAGE_TYPE || '',
      STATUS: r.STATUS || ''
    }));
    const ws = XLSX.utils.json_to_sheet(rows);
    const wb = XLSX.utils.book_new();
    XLSX.utils.book_append_sheet(wb, ws, 'Chamadas');
    XLSX.writeFile(wb, 'chamadas.xlsx');
  }

  async function fetchRange(opts){
    const options = Object.assign({ resetPage: false }, opts);
    const ds = dateStart?.value || '';
    const de = dateEnd?.value || '';
    let url = '/api/labels';
    const qp = [];
    if (ds) qp.push('from=' + encodeURIComponent(ds));
    if (de) qp.push('to=' + encodeURIComponent(de));
    if (qp.length) url += '?' + qp.join('&');
    const res = await fetch(url, { cache: 'no-cache' });
    const data = await res.json();
    lastData = data; if (options.resetPage) page = 1; populateTargets(data); render(data);
  }

  async function load(){
    ensureDefaultDateRange();
    await fetchRange({ resetPage: true });
  }

  function startAutoRefresh(){ if (refreshTimer) clearInterval(refreshTimer); refreshTimer = setInterval(() => fetchRange({ resetPage: false }), 2000); }
  function stopAutoRefresh(){ if (refreshTimer) { clearInterval(refreshTimer); refreshTimer = null; } }

  // listeners
  search.addEventListener('input', () => { page = 1; render(lastData); });
  targets.addEventListener('change', () => { page = 1; render(lastData); });
  if (statusSel) statusSel.addEventListener('change', () => { page = 1; render(lastData); });
  if (disegnoTxt) disegnoTxt.addEventListener('input', () => { page = 1; render(lastData); });
  if (exportBtn) exportBtn.addEventListener('click', exportToExcel);
  rows.addEventListener('click', async (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    const id = btn.getAttribute('data-idmsg');
    const td = btn.getAttribute('data-td');
    const c = 1;
    btn.disabled = true;
    btn.classList.add('opacity-60');
    setBtnLoading(btn, true);
    try {
      const res = await fetch('/api/labels/reprint', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ID_MSG: id, TD: td, Copies: c }) });
      if (!res.ok) {
        let msg = 'Falha na reimpress\u00E3o';
        try { const j = await res.json(); if (j && j.error) msg = j.error; } catch {}
        if (res.status === 503) showToast('error', 'Impressora indispon\u00EDvel. Tente novamente mais tarde.');
        else showToast('error', msg);
      } else {
        showToast('success', 'Reimpress\u00E3o enviada para a impressora.');
      }
    } catch (err) {
      showToast('error', 'Erro de rede na reimpress\u00E3o.');
    } finally {
      btn.disabled = false; btn.classList.remove('opacity-60'); setBtnLoading(btn, false);
    }
  });

  window.Chamadas = { reload: () => fetchRange({ resetPage: false }), start: startAutoRefresh, stop: stopAutoRefresh };
  try { document.addEventListener('chamadas:reload', () => fetchRange({ resetPage: false })); } catch {}
  try { document.addEventListener('visibilitychange', () => { if (document.hidden) stopAutoRefresh(); else startAutoRefresh(); }); } catch {}

  load();
  startAutoRefresh();
}

// Bootstrap
window.addEventListener('DOMContentLoaded', () => {
  initScan();
  initChamadas();
});
