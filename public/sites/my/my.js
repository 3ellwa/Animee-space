const reveal = () => {
  if (location.hash === '#updates') document.querySelector('#updates').open = true;
};
reveal();
window.addEventListener('hashchange', reveal);
for (const link of document.querySelectorAll('a[href="#updates"]')) {
  link.addEventListener('click', () => { document.querySelector('#updates').open = true; });
}

// The installer link works without JavaScript. Metadata only enhances its label.
try {
  const res = await fetch('/latest.json');
  if (res.ok) {
    const { version, size } = await res.json();
    if (/^\d+\.\d+\.\d+$/.test(version)) {
      const mb = size ? ' · ' + Math.round(size / 1048576) + ' MB' : '';
      document.querySelector('#dl-meta').textContent = 'Free · v' + version + mb + ' · Windows 10/11 x64';
      document.querySelector('#release').href = 'https://github.com/Endermost/Animee-space/releases/tag/app-v' + version;
    }
  }
} catch { /* Keep the platform label and direct link. */ }
