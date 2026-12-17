// Save the outgoing entry before internal navigation. Media views own their own position.
const media = () => /^\/(watch|read)\//.test(location.pathname);
export function rememberPosition() {
  if (media()) return;
  const focus = document.activeElement?.closest('a[href]');
  const anchors = [...document.links];
  const item = focus && {
    href: focus.getAttribute('href'),
    occurrence: anchors.filter((a) => a.href === focus.href).indexOf(focus),
    top: focus.getBoundingClientRect().top,
  };
  const offsets = [...document.querySelectorAll('.shelf-track')].map((el) => el.scrollLeft);
  history.replaceState({ ...history.state, position: { y: scrollY, item, offsets } }, '');
}
export function restorePosition(pos, alive) {
  if (!pos || media()) return;
  const start = performance.now();
  let stopped = false;
  const events = ['wheel', 'touchstart', 'keydown', 'pointerdown'];
  function stop() {
    stopped = true;
    events.forEach((e) => window.removeEventListener(e, stop));
  }
  events.forEach((e) => window.addEventListener(e, stop, { passive: true }));
  function attempt() {
    if (stopped || !alive() || performance.now() - start > 4000) return stop();
    const item = pos.item;
    const target =
      item && [...document.links].filter((a) => a.getAttribute('href') === item.href)[item.occurrence];
    window.scrollTo({
      top: target ? scrollY + target.getBoundingClientRect().top - item.top : pos.y,
      behavior: 'instant',
    });
    document.querySelectorAll('.shelf-track').forEach((el, i) => {
      if (pos.offsets[i]) el.scrollLeft = pos.offsets[i];
    });
    if (target) {
      target.focus({ preventScroll: true });
      if (performance.now() - start > 450) return stop();
    } else if (!item && Math.abs(scrollY - pos.y) < 2) return stop();
    setTimeout(attempt, 80);
  }
  requestAnimationFrame(attempt);
}
