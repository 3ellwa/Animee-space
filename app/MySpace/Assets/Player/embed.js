// Holds one server's web player for the my space app, like the website's player page does.
// The app passes the player's address, its origin and whether to sandbox it in the query. Only
// messages from that frame and that origin are passed on to the app; the app's commands go only
// to that frame and that origin.
(() => {
  const params = new URLSearchParams(location.search);
  let src, origin;
  try {
    src = new URL(params.get('src') || '');
    origin = new URL(params.get('origin') || '').origin;
  } catch { return; }
  if (src.protocol !== 'https:' || src.origin !== origin) return;

  const frame = document.createElement('iframe');
  frame.title = 'Episode player';
  frame.allow = 'autoplay; fullscreen; picture-in-picture; encrypted-media';
  frame.allowFullscreen = true;
  // Some players refuse to play when they see where they're embedded: they get no referrer.
  frame.referrerPolicy = params.get('noref') === '1' ? 'no-referrer' : 'strict-origin-when-cross-origin';
  // Without allow-popups or allow-top-navigation: ad tabs, pop-ups and redirects are stopped.
  if (params.get('sandbox') === '1') {
    frame.setAttribute('sandbox', 'allow-scripts allow-same-origin allow-presentation allow-forms allow-orientation-lock');
  }
  frame.src = src.toString();
  document.body.appendChild(frame);

  const host = window.chrome && window.chrome.webview;
  if (!host) return;
  window.addEventListener('message', (event) => {
    if (event.source !== frame.contentWindow || event.origin !== origin) return;
    let text;
    try { text = typeof event.data === 'string' ? event.data : JSON.stringify(event.data); } catch { return; }
    if (typeof text === 'string' && text.length < 20000) host.postMessage(text);
  });
  host.addEventListener('message', (event) => {
    try { frame.contentWindow.postMessage(event.data, origin); } catch { /* frame gone */ }
  });
})();
