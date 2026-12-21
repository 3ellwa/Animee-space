import { SITE } from './site.js';

const button = document.querySelector('.em-trigger');
const modal = document.getElementById('em-products');
if (button && modal) {
  const current = modal.querySelector('[data-product="' + SITE + '"]');
  current?.setAttribute('aria-current', 'page');
  const close = () => modal.close();
  button.addEventListener('click', () => {
    document.getElementById('nav-links')?.classList.remove('open');
    document.getElementById('menu-btn')?.setAttribute('aria-expanded', 'false');
    modal.showModal();
  });
  modal.querySelector('button').addEventListener('click', close);
  modal.addEventListener('click', event => {
    if (event.target === modal || event.target.closest('a')) close();
  });
  modal.addEventListener('close', () => button.focus({ preventScroll: true }));
  modal.addEventListener('keydown', event => {
    if (!['ArrowUp','ArrowDown','ArrowLeft','ArrowRight'].includes(event.key)) return;
    const items = [...modal.querySelectorAll('button,a')];
    const index = items.indexOf(document.activeElement);
    const step = {ArrowLeft:-1,ArrowRight:1,ArrowUp:-3,ArrowDown:3}[event.key];
    event.preventDefault();
    event.stopPropagation();
    items[(index + step + items.length) % items.length].focus();
  });
  window.addEventListener('animee:navigate', () => { if (modal.open) close(); });
}
