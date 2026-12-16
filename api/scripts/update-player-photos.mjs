// Rebuilds player-photos.json: freely licensed pictures from Wikimedia Commons, with the credit
// each one needs. Run it after a transfer window: node api/scripts/update-player-photos.mjs
//
// A player is matched to Wikidata by their Opta ID (the feed's `code`), or failing that by
// birth date and name. Anyone not matched has no picture, which is better than the wrong one.
import { writeFile } from 'node:fs/promises';

const OUTPUT = new URL('../src/PremLeague.Api/Football/player-photos.json', import.meta.url);
const HEADERS = { 'User-Agent': 'TopCorner-photo-script/1.0' };
const THUMBNAIL_WIDTH = 250; // one of the widths Wikimedia serves to other sites

async function getJson(url, options = {}) {
  for (let attempt = 1; ; attempt++) {
    const response = await fetch(url, { ...options, headers: { ...HEADERS, ...options.headers } });
    if (response.ok) return response.json();
    if (attempt === 4) throw new Error(`${response.status} from ${new URL(url).host}`);
    await new Promise((done) => setTimeout(done, attempt * 5000));
  }
}

const sparql = async (query) => (await getJson('https://query.wikidata.org/sparql?format=json', {
  method: 'POST',
  headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
  body: new URLSearchParams({ query }),
})).results.bindings;

const chunks = (list, size) =>
  Array.from({ length: Math.ceil(list.length / size) }, (_, i) => list.slice(i * size, (i + 1) * size));

const words = (text) => new Set(text.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase()
  .replace(/ø/g, 'o').replace(/đ/g, 'd').replace(/ł/g, 'l').split(/[^a-z]+/).filter((w) => w.length > 2));

const feed = await getJson('https://fantasy.premierleague.com/api/bootstrap-static/');
const players = feed.elements.filter((p) => p.status !== 'u');
const found = new Map(); // code -> Commons file name

const fileName = (url) => decodeURIComponent(url.split('Special:FilePath/')[1]).replace(/_/g, ' ');

for (const batch of chunks(players, 200)) {
  const codes = batch.map((p) => `"${p.code}"`).join(' ');
  const rows = await sparql(`SELECT ?code ?image WHERE {
    VALUES ?code { ${codes} } ?item wdt:P8736 ?code; wdt:P18 ?image. }`);
  for (const row of rows) found.set(Number(row.code.value), fileName(row.image.value));
}
const byId = found.size;

const sharedNames = (player, candidate) =>
  [...words(`${player.first_name} ${player.second_name} ${player.web_name} ${player.known_name ?? ''}`)]
    .filter((word) => candidate.names.has(word)).length;

const rest = players.filter((p) => !found.has(p.code) && p.birth_date);
for (const batch of chunks(rest, 40)) {
  const dates = [...new Set(batch.map((p) => `"${p.birth_date}T00:00:00Z"^^xsd:dateTime`))].join(' ');
  const rows = await sparql(`SELECT ?item ?born ?image ?name WHERE {
    VALUES ?born { ${dates} }
    ?item wdt:P569 ?born; wdt:P106 wd:Q937857; wdt:P18 ?image; rdfs:label|skos:altLabel ?name.
    FILTER(LANG(?name) IN ("en", "mul")) }`);

  const candidates = new Map();
  for (const row of rows) {
    const id = row.item.value;
    if (!candidates.has(id)) {
      candidates.set(id, { born: row.born.value.slice(0, 10), image: fileName(row.image.value), names: new Set() });
    }
    for (const word of words(row.name.value)) candidates.get(id).names.add(word);
  }

  const candidateFor = (image) => [...candidates.values()].find((c) => c.image === image);

  for (const player of batch) {
    const scored = [...candidates.values()]
      .filter((c) => c.born === player.birth_date)
      .map((c) => ({ image: c.image, shared: sharedNames(player, c) }))
      // Twins share a birthday and a surname, so the picture must not fit someone else better
      .filter((c, _, all) => c.shared > 0 && !players.some((other) => other !== player
        && other.birth_date === player.birth_date && sharedNames(other, candidateFor(c.image)) >= c.shared))
      .sort((a, b) => b.shared - a.shared);
    if (scored.length && scored[0].shared !== scored[1]?.shared) found.set(player.code, scored[0].image);
  }
}

// Who took each picture, and under which licence
const plainText = (html = '') => html.replace(/<style[\s\S]*?<\/style>|<[^>]*>/g, ' ')
  .replace(/&amp;/g, '&').replace(/&quot;/g, '"').replace(/&#0?39;/g, "'").replace(/&nbsp;/g, ' ')
  .replace(/\s+/g, ' ').trim();

const details = new Map(); // file name -> photo
for (const batch of chunks([...new Set(found.values())], 50)) {
  const reply = await getJson('https://commons.wikimedia.org/w/api.php?' + new URLSearchParams({
    action: 'query', format: 'json', prop: 'imageinfo', iiprop: 'url|size|extmetadata',
    iiurlwidth: String(THUMBNAIL_WIDTH), titles: batch.map((name) => `File:${name}`).join('|'),
  }));
  for (const page of Object.values(reply.query.pages)) {
    const info = page.imageinfo?.[0];
    const meta = info?.extmetadata;
    const license = plainText(meta?.LicenseShortName?.value);
    const author = plainText(meta?.Artist?.value) || plainText(meta?.Credit?.value);
    if (!info?.thumburl || !license || !author) continue; // can't be credited, so can't be used
    details.set(page.title.slice('File:'.length), {
      url: info.thumburl.split('?')[0],
      width: info.thumbwidth,
      height: info.thumbheight,
      author: author.length > 80 ? `${author.slice(0, 77)}...` : author,
      license,
      page: info.descriptionurl,
    });
  }
}

const photos = Object.fromEntries([...found]
  .filter(([, name]) => details.has(name))
  .sort(([a], [b]) => a - b)
  .map(([code, name]) => [code, details.get(name)]));

// One player a line, so a later run gives a readable diff
const lines = Object.entries(photos).map(([code, photo]) => `  "${code}": ${JSON.stringify(photo)}`);
await writeFile(OUTPUT, `{\n${lines.join(',\n')}\n}\n`);

console.log(`${lines.length} of ${players.length} players have a picture (${byId} matched by ID)`);
