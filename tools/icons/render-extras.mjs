// Renders the ThixGit files that are not part of the icon system's render.mjs: the full logo (icon + word mark), the macOS menu bar
// template and the Windows tray icon. The app icon itself comes from Matthix.Apps (tools/icon-system, entry ThixGit) – see branding/README.md.
//
//   node tools/icons/render-extras.mjs            (Matthix.Apps is the sibling folder – or MATTHIX_APPS=<folder> –, npm install done in
//                                                  its tools/icon-system)
//
// Writes branding/logo-full.svg (from branding/icon.svg), branding/png/thixgit-full.png, branding/png/thixgit-tray-44.png,
// src/ThixGit/Assets/tray-macos.png and src/ThixGit/Assets/tray-windows.ico. resvg renders (no browser).
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const matthixApps = process.env.MATTHIX_APPS || path.resolve(root, '..', 'Matthix.Apps');
const iconSystem = path.join(matthixApps, 'tools', 'icon-system', 'package.json');
const { Resvg } = createRequire(iconSystem)('@resvg/resvg-js');
const accent = '#10B094';
const at = (...p) => path.join(root, ...p);

// Full logo: the tile scaled to 200 px high, the word mark "Thix" in ink, "Git" in the accent (like ThixGlide's logo-full.svg).
const tile = fs.readFileSync(at('branding', 'icon.svg'), 'utf8');
const inner = tile.replace(/^[\s\S]*?<svg[^>]*>\s*<!--[\s\S]*?-->\s*/, '').replace(/<\/svg>\s*$/, '').trimEnd();
const full = `<svg xmlns="http://www.w3.org/2000/svg" width="600" height="200" viewBox="0 0 600 200">
  <!-- ThixGit full logo: the app icon of the icon system (Matthix.Apps tools/icon-system, ThixGit) + word mark ("Thix" ink, "Git" accent ${accent}). For headers, README, about pages. -->
  <g transform="scale(0.78125)">
  ${inner.split('\n').map((l) => l.trim()).join('\n  ')}
  </g>
  <text x="228" y="134" font-family="'SF Pro Display', 'Segoe UI Variable Display', 'Segoe UI', Inter, 'Helvetica Neue', Arial, sans-serif" font-size="104" font-weight="650" letter-spacing="-2">
    <tspan fill="#111827">Thix</tspan><tspan fill="${accent}">Git</tspan>
  </text>
</svg>
`;
fs.writeFileSync(at('branding', 'logo-full.svg'), full);
// resvg sees only the regular instance of the variable "Segoe UI Variable" and no weight 650: the PNG uses the static Segoe UI Bold.
const forPng = full.replace(/font-family="[^"]*"/, `font-family="'Segoe UI', 'Helvetica Neue', Arial, sans-serif"`).replace('font-weight="650"', 'font-weight="700"');
fs.writeFileSync(at('branding', 'png', 'thixgit-full.png'), new Resvg(forPng, { font: { loadSystemFonts: true } }).render().asPng());

const pngAt = (svg, size) => new Resvg(svg, { fitTo: { mode: 'width', value: size }, background: 'rgba(0,0,0,0)' }).render().asPng();

// macOS menu bar: template image (black + alpha), 22 pt = 44 px.
const tray = fs.readFileSync(at('branding', 'logo-tray.svg'), 'utf8');
fs.writeFileSync(at('branding', 'png', 'thixgit-tray-44.png'), pngAt(tray, 44));
fs.writeFileSync(at('src', 'ThixGit', 'Assets', 'tray-macos.png'), pngAt(tray, 44));

// Windows tray: the small icon (thicker lines, fewer commits) in every size, as an ICO with PNG entries.
const small = fs.readFileSync(at('branding', 'icon-small.svg'), 'utf8');
const sizes = [16, 20, 24, 32, 40, 48];
const images = sizes.map((s) => pngAt(small, s));
const head = Buffer.alloc(6 + 16 * sizes.length);
head.writeUInt16LE(1, 2);
head.writeUInt16LE(sizes.length, 4);
let offset = head.length;
sizes.forEach((s, i) => {
  const e = 6 + 16 * i;
  head[e] = s;
  head[e + 1] = s;
  head.writeUInt16LE(1, e + 4);
  head.writeUInt16LE(32, e + 6);
  head.writeUInt32LE(images[i].length, e + 8);
  head.writeUInt32LE(offset, e + 12);
  offset += images[i].length;
});
fs.writeFileSync(at('src', 'ThixGit', 'Assets', 'tray-windows.ico'), Buffer.concat([head, ...images]));
console.log('logo-full, tray-macos, tray-windows -> ' + root);
