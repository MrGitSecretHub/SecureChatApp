const CACHE = 'securechat-web-v37';
const ASSETS = [
  '/app/',
  '/app/index.html',
  '/app/styles.css',
  '/app/app.js',
  '/app/crypto.js',
  '/app/player.html',
  '/app/player.css',
  '/app/player.js',
  '/app/qrcode.js',
  '/app/livekit-client.umd.js',
  '/app/livekit-client.e2ee.worker.js',
  '/app/manifest.json',
  '/app/vendor/signalr.min.js',
  '/app/icons/icon-192.png',
  '/app/icons/icon-512.png',
  '/app/icons/icon-maskable-512.png',
];

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches.open(CACHE)
      .then((cache) => cache.addAll(ASSETS))
      .then(() => self.skipWaiting())
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const keys = await caches.keys();
    const oldCaches = keys.filter((key) => key !== CACHE && key.startsWith('securechat-web-'));
    await Promise.all(oldCaches.map((key) => caches.delete(key)));
    await self.clients.claim();
    if (oldCaches.length > 0) {
      const clients = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
      for (const client of clients) {
        if (client.url && client.url.includes('/app/')) {
          try { await client.navigate(client.url); } catch { /* ignore */ }
        }
      }
    }
  })());
});

self.addEventListener('fetch', (event) => {
  const request = event.request;
  if (request.method !== 'GET') return;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;
  if (!url.pathname.startsWith('/app/')) return;

  if (request.mode === 'navigate') {
    const pagePath = url.pathname === '/app/player.html' ? '/app/player.html' : '/app/index.html';
    event.respondWith((async () => {
      try {
        const fresh = await fetch(request, { cache: 'no-cache' });
        if (pagePath === '/app/index.html') {
          const cache = await caches.open(CACHE);
          cache.put('/app/index.html', fresh.clone()).catch(() => {});
        }
        return fresh;
      } catch {
        return (await caches.match(pagePath)) ||
          (await caches.match('/app/index.html')) ||
          (await caches.match('/app/')) ||
          Response.error();
      }
    })());
    return;
  }

  event.respondWith((async () => {
    try {
      const fresh = await fetch(request, { cache: 'no-cache' });
      if (fresh && fresh.ok) {
        const cache = await caches.open(CACHE);
        cache.put(request, fresh.clone()).catch(() => {});
      }
      return fresh;
    } catch {
      const cached = await caches.match(request);
      return cached || Response.error();
    }
  })());
});
