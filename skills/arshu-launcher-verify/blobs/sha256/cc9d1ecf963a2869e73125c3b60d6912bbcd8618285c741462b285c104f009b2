#!/usr/bin/env node
// record.mjs - the recordings of the arshu-launcher-verify page.
//   node record.mjs walkthrough --url http://127.0.0.1:<port>/ [--repo DIR]   tours the page in a new tab of the session's browser; never presses Run
//   node record.mjs trim <folder> [--since <ms>]                               shortens what stands still in every .gif and .mp4 under <folder>
// The walkthrough records the tab through DevTools, so the desktop stays free to use (keep that browser window open, not minimised).
// Output: <repo>/ArshuCaptures/lv-walkthrough/. Needs ffmpeg and ffprobe; playwright-core as the arshu-browser skill installs it.
import { createRequire } from 'node:module';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const argv = process.argv.slice(2);
const opt = (name, fallback) => { const i = argv.indexOf(name); return i >= 0 && i + 1 < argv.length ? argv[i + 1] : fallback; };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const REPO = path.resolve(opt('--repo', process.cwd()));
const OS = { win32: 'win64', darwin: 'osxarm64' }[process.platform] || 'linux64';

// frames that differ by next to nothing are one picture, which lasts at most 1.2 s; the end is held 1.5 s
const STILL = "fps=8,mpdecimate=hi=3072:lo=640:frac=0.5,setpts='if(eq(N,0),0,PREV_OUTPTS+min(PTS-PREV_INPTS,1.2/TB))',fps=8,tpad=stop_mode=clone:stop_duration=1.5";
const GIF = `${STILL},split[a][b];[a]palettegen=max_colors=64:stats_mode=diff[p];[b][p]paletteuse=dither=none:diff_mode=rectangle`;

function tool(name, args, cwd) {
    const r = spawnSync(name, args, { cwd, windowsHide: true, encoding: 'utf8' });
    if (r.status !== 0) throw new Error(`${name}: ${String(r.stderr || r.error?.message).trim().split('\n')[0]}`);
    return r.stdout;
}
const seconds = (file) => Math.round(Number(tool('ffprobe', ['-v', 'error', '-show_entries', 'format=duration', '-of', 'csv=p=0', path.resolve(file)])) * 10) / 10;

// ------------------------------------------------------------------ trim
function trim(folder) {
    let before = 0, after = 0, count = 0;
    const since = Number(opt('--since', '0'));   // only what a run wrote: an older clip stays byte for byte
    for (const rel of fs.readdirSync(folder, { recursive: true })) {
        const file = path.resolve(folder, rel), ext = path.extname(file).toLowerCase();
        if ((ext !== '.gif' && ext !== '.mp4') || fs.statSync(file).mtimeMs < since) continue;
        const out = `${file}.trim${ext}`, was = seconds(file);
        tool('ffmpeg', ['-v', 'error', '-y', '-i', file, ...(ext === '.gif' ? ['-filter_complex', GIF] : ['-vf', `${STILL},scale=trunc(iw/2)*2:-2`, '-pix_fmt', 'yuv420p', '-an']), out]);
        const now = seconds(out);
        // only a shorter clip replaces the one that was there
        if (now < was - 0.5) fs.renameSync(out, file); else fs.rmSync(out);
        before += was; after += Math.min(now, was); count++;
    }
    console.log(`trimmed ${count} clip(s): ${Math.round(before)} s -> ${Math.round(after)} s`);
}

// ------------------------------------------------------------------ walkthrough
async function walkthrough() {
    const url = opt('--url', '');
    if (!url) throw new Error('walkthrough needs --url, the address of the page');
    const session = (() => { try { return JSON.parse(fs.readFileSync(path.join(REPO, '.arshu', 'arshu-launcher', 'session.json'), 'utf8')); } catch { return null; } })();
    const cdp = process.env.ARSHU_CDP || session?.cdp;
    if (!cdp) throw new Error('no session browser: start the launcher first (or set ARSHU_CDP)');
    const OUT = path.join(REPO, 'ArshuCaptures', 'lv-walkthrough');
    fs.rmSync(OUT, { recursive: true, force: true });
    fs.mkdirSync(path.join(OUT, OS, 'media'), { recursive: true });
    const { chromium } = createRequire(import.meta.url)(path.join(os.homedir(), '.arshu-browser', 'node', 'node_modules', 'playwright-core'));
    const browser = await chromium.connectOverCDP(cdp);
    const page = await browser.contexts()[0].newPage();
    const results = [];
    let frames = null;
    try {
        await page.emulateMedia({ colorScheme: null });
        // the launcher's bar and the folders of this machine are not for a recording
        const pairs = [[REPO, '<folder>'], [REPO.replace(/\\/g, '/'), '<folder>'], [os.homedir(), '<home>'], [os.homedir().replace(/\\/g, '/'), '<home>']];
        await page.addInitScript(`(()=>{const pairs=${JSON.stringify(pairs)};const mask=(t)=>pairs.reduce((s,[a,b])=>s.split(a).join(b),t);
const walk=(root)=>{if(root.nodeType===3){const t=mask(root.nodeValue);if(t!==root.nodeValue)root.nodeValue=t;return}const w=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);let n;while((n=w.nextNode()))walk(n);
if(root.querySelectorAll)for(const e of root.querySelectorAll('input[type=text]'))if(mask(e.value)!==e.value)e.value=mask(e.value)};
addEventListener('DOMContentLoaded',()=>{const s=document.createElement('style');s.textContent='#jc-costbar{display:none!important}#recfield{display:none!important}';document.documentElement.appendChild(s);walk(document.documentElement);
new MutationObserver((l)=>{for(const m of l){if(m.type==='characterData')walk(m.target);else m.addedNodes.forEach(walk)}}).observe(document.documentElement,{subtree:true,childList:true,characterData:true});
setInterval(()=>walk(document.documentElement),200)})})()`);
        await page.goto(url);
        await page.bringToFront();
        const groups = page.locator('#groups input[type=checkbox]');
        await groups.first().waitFor({ timeout: 180000 });
        const cdpSession = await page.context().newCDPSession(page);
        cdpSession.on('Page.screencastFrame', (f) => { frames?.push({ data: f.data, at: Date.now() }); cdpSession.send('Page.screencastFrameAck', { sessionId: f.sessionId }).catch(() => {}); });

        const show = async (loc) => { await loc.evaluate((e) => e.scrollIntoView({ block: 'center', behavior: 'smooth' })); await sleep(900); };
        const click = async (loc) => {
            await show(loc);
            const box = await loc.boundingBox();
            if (box) await page.evaluate(([x, y]) => {
                let dot = document.getElementById('lv-pointer');
                if (!dot) { dot = document.createElement('div'); dot.id = 'lv-pointer'; dot.style.cssText = 'position:fixed;z-index:2147483647;width:18px;height:18px;margin:-9px;border-radius:50%;border:3px solid #d00;pointer-events:none;transition:left .4s,top .4s;left:50%;top:50%'; document.documentElement.append(dot); }
                dot.getBoundingClientRect(); dot.style.left = x + 'px'; dot.style.top = y + 'px';
            }, [box.x + box.width / 2, box.y + box.height / 2]);
            await sleep(500);
            await loc.click();
            await sleep(700);
        };
        const group = (name) => page.locator('#groups label').filter({ hasText: name }).first();

        const parts = [
            { id: 'W01', title: 'choose the assistant', task: 'The page builds the runner command line; ticking another assistant adds it.', play: async () => {
                await show(page.locator('#harnesses')); await sleep(900);
                await click(page.locator('#harnesses label').filter({ hasText: /^\s*codex\s*$/ })); await show(page.locator('#cmd')); await sleep(900);
                await click(page.locator('#harnesses label').filter({ hasText: /^\s*codex\s*$/ }));
            } },
            { id: 'W02', title: 'choose test groups and scenarios', task: 'A whole group or single scenarios are ticked; Run is offered only then.', play: async () => {
                await click(group('terminal')); await show(page.locator('#cmd')); await sleep(900); await show(page.locator('#run')); await sleep(900);
                await click(group('terminal'));
                await click(group('T1 Launcher without a skill')); await click(group('T6 Layout')); await show(page.locator('#cmd')); await sleep(1200);
                await click(group('T1 Launcher without a skill')); await click(group('T6 Layout'));
            } },
            { id: 'W03', title: 'advanced options', task: 'The options of the runner itself: retry, stop after failures, slow motion.', play: async () => {
                await click(page.locator('#adv')); await show(page.locator('#advanced')); await sleep(1800);
                await click(page.locator('#adv'));
            } },
            { id: 'W04', title: 'the runs and the verification index', task: 'The runs of this page and the links to what every run recorded.', play: async () => {
                await show(page.locator('#runs')); await sleep(1800);
                await show(page.locator('#verifs')); await sleep(1800);
            } },
        ];
        for (const p of parts) {
            console.log(`${p.id} ${p.title}`);
            const r = { id: p.id, title: p.title, task: p.task, result: 'pass', note: '', date: new Date().toISOString().slice(0, 10) };
            results.push(r);
            const started = Date.now();
            await page.evaluate(() => window.scrollTo(0, 0));
            await sleep(400);
            frames = [];
            await cdpSession.send('Page.startScreencast', { format: 'png', maxWidth: 1280, maxHeight: 900 });
            try { await sleep(600); await p.play(); await sleep(800); } catch (e) { r.result = 'FAIL'; r.note = e.message.split('\n')[0]; console.log(r.note); }
            await cdpSession.send('Page.stopScreencast').catch(() => {});
            const taken = frames, end = Date.now();
            frames = null;
            r.seconds = Math.round((end - started) / 1000);
            if (taken.length) { r.clip = makeMedia(taken, end, path.join(OUT, OS, 'media', p.id)); r.media = true; }
        }
    } finally {
        await page.close().catch(() => {});
        await browser.close().catch(() => {});   // a browser connected to is only disconnected
    }
    fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify(results, null, 2));
    const count = (k) => results.filter((r) => r.result === k).length;
    console.log(`${count('pass')} passed, ${count('FAIL')} failed: clips ${Math.round(results.reduce((n, r) => n + (r.clip || 0), 0))} s`);
    if (count('FAIL')) process.exitCode = 1;
}

// DevTools screencast frames, joined by ffmpeg
function makeMedia(sent, end, base) {
    const list = sent.filter((f, i) => i === 0 || f.data !== sent[i - 1].data);
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'lv-frames-'));
    try {
        const lines = [];
        list.forEach((f, i) => {
            const name = `${String(i).padStart(5, '0')}.png`;
            fs.writeFileSync(path.join(dir, name), Buffer.from(f.data, 'base64'));
            lines.push(`file '${name}'`, `duration ${Math.min(2.5, Math.max(0.04, ((list[i + 1]?.at ?? end) - f.at) / 1000)).toFixed(3)}`);
        });
        lines.push(`file '${String(list.length - 1).padStart(5, '0')}.png'`);
        fs.writeFileSync(path.join(dir, 'list.txt'), lines.join('\n'));
        const from = ['-v', 'error', '-y', '-f', 'concat', '-safe', '0', '-i', 'list.txt'];
        tool('ffmpeg', [...from, '-filter_complex', GIF.replace('split[a][b]', 'scale=800:-2:flags=lanczos,split[a][b]'), `${base}.gif`], dir);
        tool('ffmpeg', [...from, '-vf', `${STILL},scale=trunc(iw/2)*2:-2`, '-pix_fmt', 'yuv420p', `${base}.mp4`], dir);
    } finally { fs.rmSync(dir, { recursive: true, force: true }); }
    return seconds(`${base}.mp4`);
}

try {
    if (argv[0] === 'walkthrough') await walkthrough();
    else if (argv[0] === 'trim' && argv[1]) trim(path.resolve(argv[1]));
    else throw new Error('usage: node record.mjs walkthrough --url <address> [--repo DIR] | trim <folder>');
} catch (e) { console.log(e.message.split('\n')[0]); process.exitCode = 1; }
