(function initTheme(){
  try{
    const saved = localStorage.getItem('theme');
    const prefersDark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
    const useDark = saved ? saved === 'dark' : prefersDark;
    document.documentElement.classList.toggle('dark', useDark);
  }catch{}
})();

function setThemeIcon(){
  const btn = document.getElementById('theme-toggle');
  if (!btn) return;
  const isDark = document.documentElement.classList.contains('dark');
  const sun = btn.querySelector('[data-icon="sun"]');
  const moon = btn.querySelector('[data-icon="moon"]');
  if (sun) sun.classList.toggle('hidden', !isDark);
  if (moon) moon.classList.toggle('hidden', isDark);
}

function toggleTheme(){
  const isDark = document.documentElement.classList.toggle('dark');
  try{ localStorage.setItem('theme', isDark ? 'dark' : 'light'); }catch{}
  setThemeIcon();
}

async function loadHeader(title){
  try{
    const res = await fetch('/partials/header.html', { cache: 'no-cache' });
    const html = await res.text();
    const host = document.getElementById('app-header') || (()=>{ const d=document.createElement('div'); d.id='app-header'; document.body.prepend(d); return d; })();
    host.innerHTML = html;
    const elTitle = document.getElementById('header-title');
    if (elTitle) {
      const t = title || document.title || '';
      elTitle.innerHTML = t;
    }
    const btn = document.getElementById('theme-toggle');
    if (btn) btn.addEventListener('click', toggleTheme);
    setThemeIcon();
  }catch(e){ console.error('Failed to load header:', e); }
}

window.AppHeader = { loadHeader, toggleTheme };

try { document.dispatchEvent(new Event('appheader:ready')); } catch {}
