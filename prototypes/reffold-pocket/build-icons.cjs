// Run with Node and Playwright after editing the six approved SVGs.
// Each 128 px tile is rendered once at build time. WPF never parses SVG or runs a blur filter.
const { chromium } = require('playwright');
const fs = require('node:fs');
const path = require('node:path');
const output = path.resolve(__dirname, '../../src/ReferencePocket/Icons');
// Index of the first SVG shape in each moving layer, followed by the total.
const artwork = [
  ['3A-classic',  'Classic',     3, 8, 12, 13],
  ['3B-soft',     'Soft',        2, 3,  9, 13],
  ['3C-graphite', 'Graphite',    3, 7, 12, 16],
  ['3D-liquid',   'LiquidGlass', 3, 7, 17, 21],
  ['3E-frost',    'Frost',       3, 7, 11, 13],
  ['3F-aurora',   'Aurora',      3, 7, 17, 20]
];
async function render({ svg, photo, flap, mark, count }) {
  const root = new DOMParser().parseFromString(svg, 'image/svg+xml').documentElement;
  const shapes = Array.from(root.children).filter(el => !['title','defs'].includes(el.localName));
  // Glass SVGs clip the entire deck as one group. The taskbar clips it after moving the photo.
  if (shapes[0].hasAttribute('clip-path')) shapes.unshift(...shapes.shift().children);
  if (shapes.length !== count) throw Error('Check layer boundaries, actual shape count ' + shapes.length);
  const defs = root.querySelector('defs').outerHTML;
  const layers = [[0, photo], [photo, flap], [flap, mark], [mark, count]].map(([start, end]) =>
    '<svg xmlns="http://www.w3.org/2000/svg" width="512" height="512" viewBox="0 0 256 256" fill="none">' +
      defs + shapes.slice(start, end).map(el => el.outerHTML).join('') + '</svg>');
  const canvas = document.createElement('canvas');
  canvas.width = 5 * 128;
  canvas.height = 128;
  const ctx = canvas.getContext('2d');
  ctx.imageSmoothingQuality = 'high';
  for (const [index, source] of [svg, ...layers].entries()) {
    const img = new Image();
    img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(source);
    await img.decode();
    ctx.drawImage(img, 128 * index, 0, 128, 128);
  }
  return canvas.toDataURL('image/png').split(',')[1];
}
(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH});
  try {
    const page = await browser.newPage();
    fs.mkdirSync(output, {recursive:true});
    for (const [file, name, photo, flap, mark, count] of artwork) {
      const svg = fs.readFileSync(path.join(__dirname, 'svg', file + '.svg'), 'utf8');
      const data = await page.evaluate(render, {svg, photo, flap, mark, count});
      fs.writeFileSync(path.join(output, name + '.png'), Buffer.from(data, 'base64'));
      console.log(name);
    }
    fs.copyFileSync(path.join(__dirname, 'ico/3A-classic.ico'), path.join(output, 'Reffold.ico'));
  } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
