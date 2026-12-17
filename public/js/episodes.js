// Global numbers remain the stable keys for sync and shared links.
const maps = new Map();
export function rememberEpisodes(id, rows) {
  const map = {};
  for (const e of rows) if (e.season && e.episode) map[e.number] = [e.season, e.episode];
  if (!Object.keys(map).length) return;
  maps.set(String(id), map);
  try {
    localStorage.setItem('cinemee:episodes:' + id, JSON.stringify(map));
  } catch {}
}
export function episodeLabel(id, number, seasons) {
  const key = String(id);
  if (typeof window !== 'undefined' && !maps.has(key)) {
    try {
      maps.set(key, JSON.parse(localStorage.getItem('cinemee:episodes:' + key)) || {});
    } catch {
      maps.set(key, {});
    }
  }
  const hit = maps.get(key)?.[number];
  const season = seasons?.find((s) => s.startEp && number >= s.startEp && number < s.startEp + s.episodes);
  const pair = hit || (season && [season.season, number - season.startEp + 1]);
  return pair && pair.every(Number.isInteger)
    ? 'S' + pair[0] + ' · E' + pair[1]
    : 'Episode ' + Number(number);
}

export function findJump(episodes, value, selected) {
  const text = value.trim();
  const match = /^s(\d+)\s*e(\d+)$/i.exec(text);
  const season = match ? Number(match[1]) : selected;
  const number = match ? Number(match[2]) : /^\d+$/.test(text) ? Number(text) : 0;
  const rows = season == null ? episodes : episodes.filter((e) => e.season === season);
  const index = (e) => (season == null ? e.number : e.episode);
  const target = rows.find((e) => index(e) === number);
  if (target) return { target };
  if (!rows.length) return { error: 'Season unavailable. Choose a listed season.' };
  const nearest = rows.reduce((a, b) => (Math.abs(index(a) - number) <= Math.abs(index(b) - number) ? a : b));
  return {
    error:
      'Available ' +
      index(rows[0]) +
      '–' +
      index(rows.at(-1)) +
      '. Try ' +
      (nearest.label || index(nearest)) +
      '.',
  };
}
