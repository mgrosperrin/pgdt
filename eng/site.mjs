// Makes the documentation site in artifacts/site from docs/user. Usage: node eng/site.mjs
// The pages stay readable on GitHub as they are: the menu comes from docs/user/index.md, and what a page links to outside of
// docs/user goes to GitHub. docfx refuses a broken link.
import { execFileSync } from "node:child_process";
import { cpSync, globSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join, posix, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const user = join(root, "docs", "user");
const site = join(root, "artifacts", "site");
const source = join(root, "artifacts", "site-source");
const pages = join(source, "docs");
const repository = "https://github.com/mgrosperrin/pgdt";

rmSync(source, { recursive: true, force: true });
rmSync(site, { recursive: true, force: true });
cpSync(user, pages, { recursive: true });

for (const file of readdirSync(pages, { recursive: true }).filter(name => name.endsWith(".md"))) {
  const folder = posix.join("docs/user", posix.dirname(file.split(sep).join("/")));
  const text = readFileSync(join(pages, file), "utf8");
  writeFileSync(join(pages, file), text.replace(/\]\((\.\.\/[^)\s]*)\)/g, (link, target) => {
    const path = posix.join(folder, target);
    if (path.startsWith("docs/user/")) return link;
    return `](${repository}/${/\.[a-z]+(#.*)?$/i.test(path) ? "blob" : "tree"}/main/${path})`;
  }));
}

// "- **[Title](page.md)**", "- **Title**: ..." with pages under it, "  - [Title](page.md)".
const menu = [];
for (const line of readFileSync(join(user, "index.md"), "utf8").split(/\r?\n/)) {
  const item = /^( *)- \**(?:\[([^\]]+)\]\(([^)]+)\)|([^*]+))\**/.exec(line);
  if (!item || item[3]?.startsWith("../")) continue;
  const entry = { name: item[2] ?? item[4], href: item[3], items: [] };
  (item[1] ? menu.at(-1).items : menu).push(entry);
}
menu.find(entry => entry.href === "diagnostics/index.md").items = readdirSync(join(user, "diagnostics"))
  .filter(name => /^PGDT\d+\.md$/.test(name)).sort()
  .map(name => ({ name: name.slice(0, -3), href: `diagnostics/${name}`, items: [] }));

const write = (entries, indent) => entries.map(({ name, href, items }) =>
  `${indent}- name: ${JSON.stringify(name)}\n${href ? `${indent}  href: ${href}\n` : ""}`
  + (items.length > 0 ? `${indent}  items:\n${write(items, `${indent}  `)}` : "")).join("");
writeFileSync(join(pages, "toc.yml"), write(menu, ""));

// docfx shows the menu of the root at the top of each page, and the one of a folder at the side.
writeFileSync(join(source, "toc.yml"), `- name: Documentation\n  href: docs/\n- name: GitHub\n  href: ${repository}\n`);
writeFileSync(join(source, "index.md"), "---\nredirect_url: docs/index.html\n---\n");

const options = { cwd: root, stdio: "inherit" };
execFileSync("dotnet", ["tool", "restore"], options);
execFileSync("dotnet", ["docfx", "build", join("docs", "site", "docfx.json"), "--warningsAsErrors"], options);
for (const map of globSync("public/*.map", { cwd: site })) rmSync(join(site, map));
console.log(`The site is in ${relative(process.cwd(), site)}: dotnet docfx serve artifacts/site`);
