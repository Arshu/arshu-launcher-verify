#!/usr/bin/env node
// verifytest.mjs - the server of the arshu-launcher-verify skill: a page that builds the command line of CI/runVerifyLauncher.cs from the runner's own option
// list, starts the run on THIS machine, and streams the run's events to a page of its own. Local only: no other machine, no lanes, no ssh.
// It is cut from the arshu-test-local server of ArshuTools (CI/runToolsRelease.cs --verified stages it); do not edit the staged copy.
//
// A run writes <state>/runs/<id>/{events.jsonl, out.log, exit, reports/, media/}; the page follows events.jsonl.
//
//   node verifytest.mjs [--port N] [--repo DIR] [--state DIR] [--poll MS] [--runner "CMD ARGS"] [--options-json FILE]     (the last two: for the smoke test)
// Prints one line "arshu-launcher-verify: http://127.0.0.1:<port>/" when it listens. Binds to 127.0.0.1 only.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { execFile, spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const argv = process.argv.slice(2);
const opt = (name, fallback) => { const i = argv.indexOf(name); return i >= 0 && i + 1 < argv.length ? argv[i + 1] : fallback; };
const HERE = path.dirname(fileURLToPath(import.meta.url));
const REPO = path.resolve(opt('--repo', process.cwd()));
const STATE = path.resolve(opt('--state', path.join(REPO, '.verify', 'page')));
const POLL = Number(opt('--poll', '2000'));
const MAX_BACKOFF = 15000;

// A downloaded or mailed skill carries its runner under runner/ (CI/runToolsRelease.cs --verified and --skill-repo pack it): it is copied into this folder, with this
// folder's own runArshuLauncher.cs where the runner looks for it. A folder that already holds the repository's own files has no runner/ in its skill.
const CARRIED = path.join(HERE, 'runner');
if (fs.existsSync(CARRIED)) {
    const launcher = path.join(REPO, 'runArshuLauncher.cs');
    if (!fs.existsSync(launcher)) throw new Error(`arshu-launcher-verify: ${launcher} is not there: start the server from the folder of your Arshu Launcher`);
    const marker = path.join('CI', 'runVerifyLauncher.cs');
    const files = fs.readdirSync(CARRIED, { recursive: true }).filter(f => fs.statSync(path.join(CARRIED, f)).isFile() && f !== marker);
    const copies = [...files.map(f => [path.join(CARRIED, f), path.join(REPO, f)]),
        [launcher, path.join(REPO, 'csharp', 'Tools', 'ArshuLauncher', 'runArshuLauncher.cs')], [path.join(CARRIED, marker), path.join(REPO, marker)]];
    const differs = ([from, to]) => !fs.existsSync(to) || !fs.readFileSync(from).equals(fs.readFileSync(to));
    // Without the runner in place, a file that is already there and differs is the user's own: never overwritten.
    const theirs = fs.existsSync(path.join(REPO, marker)) ? undefined : copies.find(c => fs.existsSync(c[1]) && differs(c));
    if (theirs) throw new Error(`arshu-launcher-verify: ${theirs[1]} is already there and is not this skill's: use a folder of its own`);
    for (const [from, to] of copies.filter(differs)) { fs.mkdirSync(path.dirname(to), { recursive: true }); fs.copyFileSync(from, to); }
}
const RUNNER = opt('--runner', 'dotnet run CI/runVerifyLauncher.cs --').split(' ');
const OPTIONS_JSON = opt('--options-json', '');
const TOOLS_JSON = path.resolve(opt('--tools-json', path.join(HERE, 'tools.json')));
const REPORT = path.join(REPO, 'CI', 'Analysis', 'runVerifyLauncher', 'ToolsLocalReport.md');
fs.mkdirSync(path.join(STATE, 'runs'), { recursive: true });

// ---- the runs -------------------------------------------------------------------------------------------------------------------
/** run: {id, box: 'local', args, createdAt, status: starting|running|done|failed, exit, link: 'up', offset, items: [{n, kind, data}], reports: [name]} */
const runs = new Map();
const clients = new Map();   // run id -> Set of SSE responses

const runDir = id => path.join(STATE, 'runs', id);
const save = run => { fs.writeFileSync(path.join(runDir(run.id), 'run.json'), JSON.stringify(run)); };
function addItem(run, kind, data) {
    const item = { n: run.items.length + 1, kind, data };
    run.items.push(item);
    for (const res of clients.get(run.id) ?? []) sse(res, item);
    return item;
}
const sse = (res, item) => res.write(`id: ${item.n}\nevent: ${item.kind}\ndata: ${JSON.stringify(item.data)}\n\n`);
function setStatus(run, status, extra = {}) {
    Object.assign(run, { status }, extra);
    addItem(run, 'status', { status, exit: run.exit ?? null });
    save(run);
}

// ---- following a run: the files of the run's folder, read from the last complete line on -----------------------------------------
function readRun(run) {
    const dir = runDir(run.id), file = path.join(dir, 'events.jsonl');
    const size = fs.existsSync(file) ? fs.statSync(file).size : 0;
    const content = size > run.offset ? fs.readFileSync(file).subarray(run.offset) : Buffer.alloc(0);
    const exitFile = path.join(dir, 'exit');
    return { content, size, exit: fs.existsSync(exitFile) ? fs.readFileSync(exitFile, 'utf8').trim() : null };
}

function consume(run, content) {
    const end = content.lastIndexOf(0x0a);                       // only complete lines
    if (end < 0) return;
    for (const line of content.subarray(0, end + 1).toString('utf8').split('\n')) {
        if (!line.trim()) continue;
        try { addItem(run, 'ev', JSON.parse(line)); } catch { addItem(run, 'ev', { type: 'unreadable', line }); }
    }
    run.offset += end + 1;
}

async function follow(run) {
    let wait = POLL;
    while (run.status === 'starting' || run.status === 'running') {
        try {
            const got = readRun(run);
            wait = POLL;
            if (got.content.length) { if (run.status === 'starting') setStatus(run, 'running'); consume(run, got.content); save(run); }
            if (got.exit !== null && got.content.length === 0 && got.size === run.offset) { finish(run, got.exit); return; }
        } catch (e) {
            addItem(run, 'ev', { type: 'unreadable', line: String(e.message) });
            wait = Math.min(wait * 2, MAX_BACKOFF);
        }
        await new Promise(r => setTimeout(r, wait));
    }
}

function finish(run, exit) {
    const reports = [];
    const name = 'ToolsLocalReport.md';
    if (fs.existsSync(path.join(runDir(run.id), 'reports', name))) reports.push(name);
    run.reports = reports;
    run.endedAt = new Date().toISOString();
    setStatus(run, exit === '0' ? 'done' : 'failed', { exit: Number(exit) });
}

// ---- the data of the pages: one function per URL, used by the API and by the HTML that carries it ----------------------------------
async function payloadOf(p) {
    let m;
    if (p === '/api/options') return { ...(await options()), boxes: ['local'] };
    if (p === '/api/tools') return toolsConfig();
    if (p === '/api/runs') return [...runs.values()].map(summary).sort((a, b) => b.createdAt.localeCompare(a.createdAt));
    if (p === '/api/verifications') return verificationRoots().map(e => ({ n: e.n, label: e.label, exists: fs.existsSync(e.root), link: `/verification/${e.n}/`, platforms: platformsOf(e.root).map(name => ({ name, link: `/verification/${e.n}/${name}/` })) }));
    if ((m = p.match(/^\/api\/run\/([\w-]+)$/))) { const run = runs.get(m[1]); return run ? { ...summary(run), items: run.items } : null; }
    return null;
}
/** tools.json with the launch path filled in: the folder this server runs in (the repository the runner sits in), the only place the Launcher is tested here. */
function toolsConfig() {
    const cfg = JSON.parse(fs.readFileSync(TOOLS_JSON, 'utf8'));
    for (const t of cfg.tools) for (const v of t.variants) v.launchPath = { local: REPO };
    return cfg;
}
/** A page with the data it would fetch first already inside it (window.__INIT, by URL): it paints complete, with no empty frame while the requests are answered. */
async function pageWithData(file, urls) {
    const init = {};
    for (const u of urls) { try { init[u] = await payloadOf(u); } catch { /* the page fetches it itself */ } }
    const tag = '<script>window.__INIT = ' + JSON.stringify(init).replace(/</g, '\\u003c') + ';</script>';
    return fs.readFileSync(path.join(HERE, file), 'utf8').replace('</head>', tag + '\n</head>');
}

// ---- starting a run -------------------------------------------------------------------------------------------------------------
let optionsCache = null;
function dotnetOptions() {
    return new Promise((resolve, reject) => {
        if (OPTIONS_JSON) { resolve(JSON.parse(fs.readFileSync(OPTIONS_JSON, 'utf8'))); return; }
        const [cmd, ...rest] = RUNNER;
        execFile(cmd, [...rest, '--list-options'], { cwd: REPO, maxBuffer: 16 << 20, encoding: 'utf8' }, (err, stdout) => {
            const at = stdout.search(/\{\s*"runner"/);   // the build's warnings come first; the document starts at its "runner" key (CRLF on Windows)
            if (err || at < 0) reject(new Error('the runner did not print its options: ' + (err?.message ?? stdout.slice(0, 200))));
            else resolve(JSON.parse(stdout.slice(at)));
        });
    });
}
const options = async () => (optionsCache ??= await dotnetOptions());

const SAFE = /^[A-Za-z0-9_.,:\\/~-]+$/;
/** The args the page may send, checked against the runner's own option list: [{name, value?}] -> argv. */
async function checkedArgs(list) {
    const known = new Map((await options()).options.map(o => [o.name, o]));
    const argvOut = [];
    for (const { name, value } of list) {
        const o = known.get(name);
        if (!o || o.kind === 'maintenance' || o.kind === 'managed') throw new Error(`option ${name} is not one a page may send`);
        argvOut.push(name);
        if (o.kind === 'flag') continue;
        const v = String(value ?? '');
        if (!v || !SAFE.test(v)) throw new Error(`option ${name}: the value '${v}' is empty or has characters the trigger cannot pass`);
        if (o.kind === 'choice' && !o.choices.includes(v)) throw new Error(`option ${name}: '${v}' is not one of ${o.choices.join(', ')}`);
        if (o.kind === 'list' && !v.split(',').every(x => o.choices.includes(x))) throw new Error(`option ${name}: '${v}' has a choice outside ${o.choices.join(', ')}`);
        if (o.kind === 'number' && !/^\d+$/.test(v)) throw new Error(`option ${name}: '${v}' is not a number`);
        argvOut.push(v);
    }
    return argvOut;
}

const busy = () => [...runs.values()].some(r => r.status === 'starting' || r.status === 'running');

// ---- recordings: the walkthrough (record.mjs) and the trimming of what a recorded verification run wrote -------------------------------
const RECORD = path.join(HERE, 'record.mjs');
const WALKTHROUGH = path.join(REPO, 'ArshuCaptures', 'lv-walkthrough');
let recording = { running: false, line: '' };
const sizeOf = f => { try { const s = fs.statSync(f); return s.isDirectory() ? fs.readdirSync(f).reduce((n, x) => n + sizeOf(path.join(f, x)), 0) : s.size; } catch { return 0; } };
// what Clear Recordings removes: the walkthrough's clips and the clips kept with each finished run. The Verification folder is never touched.
const recordingDirs = () => [WALKTHROUGH, ...[...runs.values()].filter(r => r.status === 'done' || r.status === 'failed').map(r => path.join(runDir(r.id), 'media'))];
const recordState = () => ({ ...recording, size: recordingDirs().reduce((n, d) => n + sizeOf(d), 0) });
/** Runs record.mjs and keeps its last line as what the page shows. */
function record(args, then) {
    const child = spawn(process.execPath, [RECORD, ...args], { cwd: REPO, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
    const read = d => { recording.line = String(d).trim().split('\n').pop().slice(0, 200) || recording.line; };
    child.stdout.on('data', read); child.stderr.on('data', read);
    child.on('error', e => { recording = { running: false, line: e.message }; then?.(1); });
    child.on('close', code => { recording.running = false; then?.(code); });
}
function startWalkthrough() {
    if (busy() || recording.running) throw new Error('a run or a recording is still going: wait for it to end');
    recording = { running: true, line: 'starting the walkthrough' };
    record(['walkthrough', '--url', `http://127.0.0.1:${server.address().port}/`, '--repo', REPO]);
}

async function startRun({ args, trim }) {
    if (recording.running) throw new Error('a recording is still going: wait for it to end');
    if (busy()) throw new Error('a run is still going on this machine: wait for it to end (one run at a time)');
    const argvList = await checkedArgs(args);
    const id = new Date().toISOString().replace(/[-:T]/g, '').slice(0, 14) + '-' + crypto.randomBytes(3).toString('hex');
    const started = Date.now();
    const run = { id, box: 'local', args: argvList, createdAt: new Date().toISOString(), status: 'starting', exit: null, link: 'up', offset: 0, items: [], reports: [] };
    fs.mkdirSync(runDir(id), { recursive: true });
    runs.set(id, run);
    save(run);
    const [cmd, ...rest] = RUNNER;
    const child = spawn(cmd, [...rest, ...argvList, '--events', path.join(runDir(id), 'events.jsonl'), '--shots', path.join(runDir(id), 'media')], { cwd: REPO, stdio: ['ignore', fs.openSync(path.join(runDir(id), 'out.log'), 'w'), 2], windowsHide: true });
    child.on('close', code => {
        fs.mkdirSync(path.join(runDir(id), 'reports'), { recursive: true });
        if (fs.existsSync(REPORT)) fs.copyFileSync(REPORT, path.join(runDir(id), 'reports', 'ToolsLocalReport.md'));
        const end = () => fs.writeFileSync(path.join(runDir(id), 'exit'), String(code ?? 1) + '\n');
        // Record Verification: what the run wrote is trimmed, in the Verification folder and in the run's own folder, before the run counts as ended
        const folders = trim ? [path.join(REPO, 'Verification'), path.join(runDir(id), 'media')].filter(d => fs.existsSync(d)) : [];
        const next = () => {
            if (!folders.length) { end(); return; }
            recording = { running: true, line: 'trimming the still stretches' };
            record(['trim', folders.shift(), '--since', String(started)], next);
        };
        next();
    });
    child.on('error', e => { fs.writeFileSync(path.join(runDir(id), 'out.log'), String(e)); fs.writeFileSync(path.join(runDir(id), 'exit'), '1\n'); });
    follow(run);
    return run;
}

// ---- the web server -------------------------------------------------------------------------------------------------------------
const TYPES = { '.html': 'text/html; charset=utf-8', '.md': 'text/markdown; charset=utf-8', '.json': 'application/json', '.log': 'text/plain; charset=utf-8', '.png': 'image/png', '.mp4': 'video/mp4', '.gif': 'image/gif', '.jpg': 'image/jpeg', '.webm': 'video/webm', '.svg': 'image/svg+xml', '.txt': 'text/plain; charset=utf-8' };

/** Sends a file; a video seeks with Range requests. */
function sendFile(req, res, f) {
    const size = fs.statSync(f).size, type = TYPES[path.extname(f).toLowerCase()] ?? 'application/octet-stream', range = /^bytes=(\d*)-(\d*)$/.exec(req.headers.range ?? '');
    if (range) {
        const start = range[1] ? Number(range[1]) : 0, end = range[2] ? Math.min(Number(range[2]), size - 1) : size - 1;
        if (start > end || start >= size) { res.writeHead(416, { 'content-range': `bytes */${size}` }); res.end(); return; }
        res.writeHead(206, { 'content-type': type, 'content-range': `bytes ${start}-${end}/${size}`, 'content-length': end - start + 1, 'accept-ranges': 'bytes' });
        fs.createReadStream(f, { start, end }).pipe(res); return;
    }
    res.writeHead(200, { 'content-type': type, 'content-length': size, 'accept-ranges': 'bytes' });
    fs.createReadStream(f).pipe(res);
}

// ---- the Verification folder of this repository, browsable (read-only): the runner writes its index, pages, recordings and screenshots there ----
function verificationRoots() { return [{ n: 0, label: 'Launcher (Published)', root: path.join(REPO, 'Verification') }]; }

/** The platform folders of a Verification folder (win64, linux64, osxarm64): the subfolders that hold a README.md, where this machine writes its rows, scenario pages and recordings. */
function platformsOf(root) {
    if (!fs.existsSync(root)) return [];
    return fs.readdirSync(root, { withFileTypes: true }).filter(d => d.isDirectory() && fs.existsSync(path.join(root, d.name, 'README.md'))).map(d => d.name).sort();
}

/** The few Markdown forms the Verification files use: headings, tables, bullet lists, fenced code, paragraphs, links, images, `code`, **bold**. hrefOf maps a relative link to its served address. */
function mdToHtml(md, hrefOf) {
    const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    const inline = s => esc(s)
        .replace(/&lt;br\s*\/?&gt;/gi, '<br>')   // the one tag the index rows use, for a line break inside a table cell
        .replace(/!\[([^\]]*)\]\(([^)\s]+)\)/g, (_, a, u) => `<img alt="${a}" src="${hrefOf(u)}" style="max-width:100%">`)
        .replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (_, t, u) => `<a href="${hrefOf(u)}">${t}</a>`)
        .replace(/`([^`]+)`/g, '<code>$1</code>').replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>');
    const slug = s => s.toLowerCase().replace(/[^a-z0-9 _-]/g, '').trim().replace(/ /g, '-');   // the anchor a heading gets on GitHub: "Media 16" -> media-16
    const cells = r => r.replace(/^\||\|\s*$/g, '').split('|').map(c => c.trim());
    const lines = md.replace(/\r\n/g, '\n').replace(/<!--[\s\S]*?-->/g, '').split('\n'), out = [];
    let i = 0;
    while (i < lines.length) {
        const l = lines[i]; let h;
        if (/^```/.test(l)) { const buf = []; i++; while (i < lines.length && !/^```/.test(lines[i])) buf.push(lines[i++]); i++; out.push('<pre>' + esc(buf.join('\n')) + '</pre>'); continue; }
        if ((h = /^(#{1,6}) (.*)$/.exec(l))) { out.push(`<h${h[1].length} id="${slug(h[2])}">${inline(h[2])}</h${h[1].length}>`); i++; continue; }
        if (l.startsWith('|')) {
            const rows = []; while (i < lines.length && lines[i].startsWith('|')) rows.push(lines[i++]);
            const body = rows.slice(/^\|[\s:|-]+\|?\s*$/.test(rows[1] ?? '') ? 2 : 1);
            out.push('<table><thead><tr>' + cells(rows[0]).map(c => `<th>${inline(c)}</th>`).join('') + '</tr></thead><tbody>' + body.map(r => '<tr>' + cells(r).map(c => `<td>${inline(c)}</td>`).join('') + '</tr>').join('') + '</tbody></table>'); continue;
        }
        if (/^[-*] /.test(l)) { const items = []; while (i < lines.length && /^[-*] /.test(lines[i])) items.push(lines[i++].slice(2)); out.push('<ul>' + items.map(x => `<li>${inline(x)}</li>`).join('') + '</ul>'); continue; }
        if (!l.trim()) { i++; continue; }
        const para = []; while (i < lines.length && lines[i].trim() && !/^(```|#{1,6} |\||[-*] )/.test(lines[i])) para.push(lines[i++]);
        out.push('<p>' + inline(para.join(' ')) + '</p>');
    }
    return out.join('\n');
}

/** GET /verification/<n>/<path>: a file of the tool's Verification folder (a folder shows its README.md); Markdown is shown as a page. Never outside the folder. */
function serveVerification(req, res, n, rest) {
    const entry = verificationRoots().find(e => e.n === Number(n));
    if (!entry) { res.writeHead(404); res.end('no such tool'); return; }
    const root = path.resolve(entry.root);
    let rel; try { rel = decodeURIComponent(rest); } catch { res.writeHead(400); res.end('bad path'); return; }
    let f = path.resolve(root, rel);
    if (f !== root && !f.startsWith(root + path.sep)) { res.writeHead(403); res.end('outside the Verification folder'); return; }
    if (fs.existsSync(f) && fs.statSync(f).isDirectory()) f = path.join(f, 'README.md');
    if (!fs.existsSync(f)) { res.writeHead(404); res.end(`${entry.label}: no ${path.relative(root, f) || 'Verification folder'} yet`); return; }
    if (path.extname(f).toLowerCase() !== '.md') { sendFile(req, res, f); return; }
    const dirRel = path.posix.dirname(path.relative(root, f).split(path.sep).join('/'));
    const hrefOf = u => /^([a-z]+:|#|\/)/i.test(u) ? u : `/verification/${entry.n}/` + path.posix.normalize(path.posix.join(dirRel, u)).split('/').map(encodeURIComponent).join('/');
    const crumbs = `<p class="nav"><a href="/">Run tests</a> / <a href="/verification/${entry.n}/">${entry.label} Verification</a>${path.relative(root, f) === 'README.md' ? '' : ' / ' + esc(path.relative(root, f).split(path.sep).join('/'))}</p>`;
    res.writeHead(200, { 'content-type': TYPES['.html'] });
    res.end(`<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>${entry.label} Verification</title><style>:root{color-scheme:light dark}body{max-width:1100px;margin:0 auto;padding:16px 16px 56px;font:15px/1.5 system-ui,sans-serif}table{border-collapse:collapse}td,th{border-top:1px solid #8884;padding:3px 8px;text-align:left;vertical-align:top}code,pre{background:#8882;border-radius:4px;padding:1px 4px}pre{padding:8px;overflow:auto}.nav{color:#888}</style>${crumbs}${mdToHtml(fs.readFileSync(f, 'utf8'), hrefOf)}`);
}
const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
const json = (res, code, body) => { res.writeHead(code, { 'content-type': 'application/json' }); res.end(JSON.stringify(body)); };
const readBody = req => new Promise(r => { let b = ''; req.on('data', c => b += c); req.on('end', () => r(b)); });
// A local run's recording and screenshots are written by runToolsLocal straight into the run's own folder (--shots <run folder>/media): one copy, kept by the run.
const mediaOf = run => { const d = path.join(runDir(run.id), 'media'); return fs.existsSync(d) ? fs.readdirSync(d).sort() : []; };

/** What a finished run still has to do: the scenarios of a harness that failed a check, or never finished (the runner ends every scenario with the check "the terminals the test opened are closed", so a scenario without it did not finish: a crash, a stop).
 *  Returns {ids, harnesses}: the scenario ids in plan order and the harnesses with something to do. A run has no plan when it names no tool or has nothing left. */
function rerunPlan(run) {
    if (!run.args.includes('--group') || !['done', 'failed'].includes(run.status)) return { ids: [], harnesses: [] };
    const start = run.items.find(i => i.kind === 'ev' && i.data.type === 'run-start');
    const hasSteps = run.items.some(i => i.kind === 'ev' && i.data.type === 'step');
    const ended = run.items.some(i => i.kind === 'ev' && i.data.type === 'run-end');
    if (!start && !hasSteps && ended && run.status === 'failed') {
        const hj = run.args.indexOf('--harness');
        return { ids: ['everything it asked for'], harnesses: hj >= 0 ? run.args[hj + 1].split(',').map(x => x.trim()) : ['claude'], whole: true };
    }
    const planned = start?.data.scenarios ?? [];
    const hi = run.args.indexOf('--harness');
    const harnesses = hi >= 0 ? run.args[hi + 1].split(',').map(x => x.trim()) : ['claude'];
    const finished = new Set(), failed = new Set();
    for (const i of run.items) {
        if (i.kind !== 'ev' || i.data.type !== 'step') continue;
        const m = /^\[([a-z]+)-(\w+)\]/.exec(i.data.name);
        if (!m) continue;
        const key = m[1] + '|' + m[2];
        if (!i.data.pass) failed.add(key);
        if (/the terminals the test opened are closed$/.test(i.data.name)) finished.add(key);
    }
    const todo = (h, id) => failed.has(h + '|' + id) || !finished.has(h + '|' + id);
    const ids = planned.filter(id => harnesses.some(h => todo(h, id)));
    const used = harnesses.filter(h => ids.some(id => todo(h, id)));
    return { ids, harnesses: used };
}

const summary = run => ({ id: run.id, box: run.box, args: run.args, createdAt: run.createdAt, status: run.status, exit: run.exit, link: run.link, reports: run.reports, media: mediaOf(run), mediaProblem: '', rerun: rerunPlan(run) });

/** Removes a finished run's folder and its entry; false (nothing removed) while the run is starting or running. */
function deleteRun(run) {
    if (run.status === 'starting' || run.status === 'running') return false;
    fs.rmSync(runDir(run.id), { recursive: true, force: true });
    runs.delete(run.id); clients.delete(run.id);
    return true;
}

const server = http.createServer(async (req, res) => {
    let m;
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const host = req.headers.host ?? '';
        if (!/^(127\.0\.0\.1|localhost)(:\d+)?$/.test(host)) { res.writeHead(403); res.end('wrong host'); return; }
        if (req.method === 'POST' && req.headers['x-lt'] !== '1') { res.writeHead(403); res.end('missing x-lt header'); return; }
        const p = url.pathname;
        if (p === '/' || p === '/index.html') { res.writeHead(200, { 'content-type': TYPES['.html'] }); res.end(await pageWithData('index.html', ['/api/options', '/api/tools', '/api/runs', '/api/verifications'])); return; }
        if ((m = p.match(/^\/run\/([\w-]+)$/))) { res.writeHead(200, { 'content-type': TYPES['.html'] }); res.end(await pageWithData('run.html', ['/api/options', '/api/run/' + m[1]])); return; }
        if (p === '/favicon.ico') { res.writeHead(204); res.end(); return; }
        if (p === '/api/folder') { const f = url.searchParams.get('path') ?? ''; let exists = false; try { exists = f.length > 0 && fs.statSync(f).isDirectory(); } catch { exists = false; } json(res, 200, { exists }); return; }
        if (['/api/options', '/api/tools', '/api/runs', '/api/verifications'].includes(p)) { json(res, 200, await payloadOf(p)); return; }
        if ((m = p.match(/^\/verification\/(\d+)\/(.*)$/))) { serveVerification(req, res, m[1], m[2]); return; }
        if (p === '/api/record' && req.method === 'GET') { json(res, 200, recordState()); return; }
        if (p === '/api/record' && req.method === 'POST') {
            try { startWalkthrough(); json(res, 200, recordState()); }
            catch (e) { json(res, 409, { error: e.message }); }
            return;
        }
        if (p === '/api/recordings/clear' && req.method === 'POST') {
            if (busy() || recording.running) { json(res, 409, { error: 'a run or a recording is still going' }); return; }
            for (const d of recordingDirs()) fs.rmSync(d, { recursive: true, force: true });
            recording.line = 'recordings cleared';
            json(res, 200, recordState()); return;
        }
        if (p === '/api/run' && req.method === 'POST') {
            try { json(res, 200, summary(await startRun(JSON.parse(await readBody(req))))); }
            catch (e) { json(res, 400, { error: e.message }); }
            return;
        }
        // Re-run what a finished run left: its failed and unfinished scenarios, with the same arguments (the scenario list and the harness list narrowed; the runner crosses them).
        if ((m = p.match(/^\/api\/run\/([\w-]+)\/rerun$/)) && req.method === 'POST') {
            const run = runs.get(m[1]); if (!run) { json(res, 404, { error: 'no such run' }); return; }
            const plan = rerunPlan(run);
            if (!plan.ids.length) { json(res, 409, { error: 'nothing left to run: every scenario of this run passed, or the run is still going' }); return; }
            const args = [];
            for (let i = 0; i < run.args.length; i++) {
                const a = run.args[i];
                if (!a.startsWith('--')) continue;
                const hasValue = i + 1 < run.args.length && !run.args[i + 1].startsWith('--');
                const value = hasValue ? run.args[++i] : undefined;
                if (a === '--scenario' && !plan.whole) args.push({ name: a, value: plan.ids.join(',') });
                else if (a === '--harness' && !plan.whole) args.push({ name: a, value: plan.harnesses.join(',') });
                else args.push(value === undefined ? { name: a } : { name: a, value });
            }
            if (!plan.whole && !args.some(x => x.name === '--scenario')) args.push({ name: '--scenario', value: plan.ids.join(',') });
            try { const next = await startRun({ args }); json(res, 200, { id: next.id, ids: plan.ids, harnesses: plan.harnesses }); }
            catch (e) { json(res, 400, { error: e.message }); }
            return;
        }
        // Clear all: the finished runs' records here (the Verification folder is never touched); a run still starting or running is kept.
        if (p === '/api/runs/clear' && req.method === 'POST') {
            const gone = [], kept = [];
            for (const run of [...runs.values()]) { if (deleteRun(run)) gone.push(run.id); else kept.push(run.id); }
            json(res, 200, { deleted: gone, kept, notes: [] }); return;
        }
        if ((m = p.match(/^\/api\/run\/([\w-]+)\/delete$/)) && req.method === 'POST') {
            const run = runs.get(m[1]); if (!run) { json(res, 404, { error: 'no such run' }); return; }
            if (run.status === 'starting' || run.status === 'running') { json(res, 409, { error: 'the run is still ' + run.status + '; wait for it to end' }); return; }
            deleteRun(run);
            json(res, 200, { deleted: [run.id], notes: [] });
            return;
        }
        if ((m = p.match(/^\/api\/run\/([\w-]+)$/))) { const body = await payloadOf(p); body ? json(res, 200, body) : json(res, 404, { error: 'no such run' }); return; }
        if ((m = p.match(/^\/api\/run\/([\w-]+)\/log$/))) {
            const f = path.join(runDir(m[1]), 'out.log');
            res.writeHead(200, { 'content-type': TYPES['.log'] });
            res.end(fs.existsSync(f) ? fs.readFileSync(f, 'utf8').split('\n').slice(-60).join('\n') : '(no output yet)');
            return;
        }
        if ((m = p.match(/^\/api\/run\/([\w-]+)\/stream$/))) {
            const run = runs.get(m[1]); if (!run) { json(res, 404, { error: 'no such run' }); return; }
            const after = Number(req.headers['last-event-id'] ?? url.searchParams.get('after') ?? 0) || 0;
            res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache', connection: 'keep-alive' });
            for (const item of run.items) if (item.n > after) sse(res, item);
            if (!clients.has(run.id)) clients.set(run.id, new Set());
            clients.get(run.id).add(res);
            const beat = setInterval(() => res.write(': beat\n\n'), 15000);
            req.on('close', () => { clearInterval(beat); clients.get(run.id)?.delete(res); });
            return;
        }
        if ((m = p.match(/^\/run\/([\w-]+)\/files\/([\w.-]+)$/))) {
            const f = path.join(runDir(m[1]), 'reports', m[2]);
            if (!fs.existsSync(f)) { res.writeHead(404); res.end('not fetched (yet)'); return; }
            res.writeHead(200, { 'content-type': TYPES[path.extname(f)] ?? 'text/plain; charset=utf-8' }); res.end(fs.readFileSync(f)); return;
        }
        if ((m = p.match(/^\/run\/([\w-]+)\/media\/([\w.()-]+)$/))) {
            const f = path.join(runDir(m[1]), 'media', m[2]);
            if (!fs.existsSync(f)) { res.writeHead(404); res.end('no such file'); return; }
            sendFile(req, res, f); return;
        }
        res.writeHead(404); res.end('not found');
    } catch (e) { res.writeHead(500); res.end(String(e)); }
});

// runs of an earlier server process: shown again; one that was not finished is followed again
for (const id of fs.readdirSync(path.join(STATE, 'runs'))) {
    try {
        const run = JSON.parse(fs.readFileSync(path.join(runDir(id), 'run.json'), 'utf8'));
        runs.set(run.id, run);
        if (run.status === 'starting' || run.status === 'running') follow(run);
    } catch { /* a half-written run.json of a killed server: skipped */ }
}

options().catch(() => { /* the first page asks again and shows the error */ });   // the runner's option list takes seconds (dotnet run): ask for it now, not when the first page is opened

// A fixed port: the page keeps the last Run's choices in localStorage, which belongs to the address. When the port is taken the server takes a free one and says so.
const WANT_PORT = Number(opt('--port', '47822'));
const announce = () => console.log(`arshu-launcher-verify: http://127.0.0.1:${server.address().port}/`);
server.once('error', e => { if (e.code !== 'EADDRINUSE' || WANT_PORT === 0) throw e; console.log(`arshu-launcher-verify: port ${WANT_PORT} is taken, so the page's remembered choices will not be restored here`); server.listen(0, '127.0.0.1', announce); });
server.listen(WANT_PORT, '127.0.0.1', announce);
