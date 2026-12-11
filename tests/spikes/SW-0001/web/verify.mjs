import { readFile, stat } from "node:fs/promises";

const html = await readFile(new URL("./dist/index.html", import.meta.url), "utf8");
const viteScript = /<script\b(?=[^>]*\stype\s*=\s*(["'])module\1)(?=[^>]*\ssrc\s*=\s*(["'])(\/assets\/[A-Za-z0-9_-][A-Za-z0-9._-]*\.js)\2)[^>]*>/i;
const match = html.match(viteScript);
if (!match) throw new Error("No Vite module entry script found in dist/index.html");

const entry = new URL("./dist" + match[3], import.meta.url);
const info = await stat(entry);
if (!info.isFile() || info.size === 0) throw new Error("Expected a nonempty Vite entry file");
