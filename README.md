# UI Unificada (index.html)

A aplicação agora funciona em página única (SPA simples) usando index.html.

- Abas:
  - Enviar Chamada (antes em scan.html)
  - Chamadas (antes em chamadas.html)
- Cabeçalho comum é incluído via `wwwroot/partials/header.html` usando `wwwroot/js/header.js`.

## Arquivos consolidados
- wwwroot/index.html: página única com abas e containers de UI.
- wwwroot/js/main.js: scripts unificados (toasts, tabs, módulos initScan/initChamadas).
- wwwroot/css/styles.css: estilos auxiliares (abas).
- wwwroot/js/header.js: header e toggle de tema.

Arquivos antigos foram mantidos apenas como referência, com um comentário deprecado no conteúdo:
- wwwroot/scan.html (deprecado)
- wwwroot/chamadas.html (deprecado)

## Como iniciar
1. Build e execute o Worker Service normalmente (já serve os arquivos estáticos).
2. Acesse `/` no navegador.
3. Para Configurações, acesse `/settings` (proteção por login habilitada).

## Critérios de aceite
- Todas as funções de envio de TD e listas de chamadas funcionam dentro da index.html.
- Sem erros no console.
- Layout consistente com Tailwind.
- IDs e listeners deduplicados (prefixo `scan-` e `ch-` usados para evitar conflitos).
