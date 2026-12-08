/**
 * Auto Farm Helper v1.17
 * - ส่งผลสแกนกลับ C# ผ่าน postMessage('AUTO_FARM_MAPS') ลดปัญหา ExecuteScriptAsync ค้าง
 * - ยิง MouseEvent คลิกเปิดแผนที่จริง + เทียบข้อมูลจาก Wiki (/wiki/index.html)
 * - ซ่อมอุปกรณ์ด้วยการยิง {"action":"repair"} ตรง (พร้อม fallback เดินหาป๋าหมูหริ่งแบบซ่อนหน้าต่าง)
 */
(function () {
    'use strict';

    window.__autoFarmInstalled = true;

    const STATE = {
        running: false,
        scanning: false,
        mapName: '',
        currentAction: '',
        lastError: '',
        retryCount: 0,
        maxRetries: 3,
        lastWeight: 0,
        lastDurability: 100,
        loopId: 0,
        runToken: 0
    };

    const CONFIG = {
        sellAtWeightPct: 70,
        repairAtDurabilityPct: 20,
        lowHpPct: 30,
        standUpHpPct: 90,   // ลุกจากการพักฟื้น/วาร์ปต่อเมื่อเลือดถึง % นี้ (ถ้ามีพาสซิฟที่ทำให้เลือดลด เลือดอาจไม่เต็ม 100%)
        hideTripWindows: true,   // ซ่อนหน้าต่างร้านค้า/ซ่อมของที่สคริปต์เปิดเองระหว่างทริป (false = ให้เห็นหน้าต่าง ใช้ตอนดีบั๊ก)
        requirePotions: false,
        skipHpManaCheck: true,
        wikiDataUrl: '/wiki/data/wiki_en.js',
        retryDelayMs: 10000,
        checkIntervalMs: 5000,
        actionTimeoutMs: 30000
    };

    // =========================================================
    // DOM & Click Helpers
    // =========================================================
    function getAllDocs() {
        const docs = [document];
        for (const frame of document.querySelectorAll('iframe')) {
            try {
                if (frame.contentDocument) docs.push(frame.contentDocument);
            } catch (e) { }
        }
        return docs;
    }

    function queryAllAcrossDocs(selector) {
        const results = [];
        for (const doc of getAllDocs()) {
            try {
                results.push(...doc.querySelectorAll(selector));
            } catch (e) { }
        }
        return results;
    }

    function queryFirstAcrossDocs(selector) {
        for (const doc of getAllDocs()) {
            try {
                const el = doc.querySelector(selector);
                if (el) return el;
            } catch (e) { }
        }
        return null;
    }

    function isVisible(el) {
        if (!el) return false;
        const win = el.ownerDocument?.defaultView || window;
        const style = win.getComputedStyle(el);
        if (style.display === 'none' || style.visibility === 'hidden' || Number(style.opacity) === 0) {
            return false;
        }
        return el.getClientRects().length > 0 || el.offsetParent !== null;
    }

    function realClick(el) {
        if (!el) return;
        try {
            el.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, view: window }));
            el.dispatchEvent(new MouseEvent('mouseup', { bubbles: true, cancelable: true, view: window }));
            el.click();
        } catch (e) {
            try { el.click(); } catch (_) { }
        }
    }

    function findButton(pattern) {
        return queryAllAcrossDocs('button, [role="button"]').find(
            b => !b.disabled && isVisible(b) && pattern.test((b.innerText || b.textContent || '').trim())
        );
    }

    function findButtonContains(text) {
        return queryAllAcrossDocs('button, [role="button"]').find(
            b => !b.disabled && isVisible(b) && (b.innerText || b.textContent || '').includes(text)
        );
    }

    function sleep(ms) {
        return new Promise(r => setTimeout(r, ms));
    }

    function normalizeMapName(name) {
        return (name || '')
            .toLowerCase()
            .replace(/·\s*คุณอยู่ที่นี่.*$/gi, '')
            .replace(/\d+\s*คน$/gi, '')
            .replace(/\(.*?\)/g, '')
            .replace(/\blv\.?\s*\d+(?:\s*[-–]\s*\d+)?\b/gi, '')
            .replace(/exp\s*\d+%?/gi, '')
            .replace(/\s+/g, ' ')
            .trim();
    }

    function notify(type, payload) {
        if (window.chrome && window.chrome.webview) {
            try {
                window.chrome.webview.postMessage(JSON.stringify({ type, ...payload }));
            } catch (e) { }
        }
    }

    function log(msg) {
        console.log('[AutoFarm]', msg);
        notify('AUTO_FARM_LOG', { message: msg });
    }

    function updateStatus(action) {
        STATE.currentAction = action;
        notify('AUTO_FARM_STATUS', {
            status: {
                running: STATE.running,
                mapName: STATE.mapName,
                currentAction: action,
                retryCount: STATE.retryCount,
                lastError: STATE.lastError
            }
        });
    }

    // =========================================================
    // Read Game State (ไม่เช็กยา/เลือด/มานา)
    // =========================================================
    function getPlayerLevel() {
        const text = (vis('#sq [data-f="lvs"]')?.textContent || '').trim();
        const m = text.match(/^(?:Lv\.?|เลเวล)\s*(\d+)/i);
        if (m) return Number(m[1]);
        const lvEl = queryFirstAcrossDocs('.clv, .cport, .cframe');
        const m2 = lvEl && (lvEl.textContent || '').match(/\bLv\.?\s*(\d+)\b/i);
        return m2 ? Number(m2[1]) : null;
    }

    function getWeight() {
        const match = vis('#sq [data-f="wt"]')?.textContent.replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        return match && Number(match[2]) > 0 ? (Number(match[1]) / Number(match[2])) * 100 : 0;
    }

    // ความทนทานต่ำสุดของอุปกรณ์ที่สวมอยู่ (ไม่มีข้อมูล = 100 เพื่อให้ผู้เรียกเดิมทำงานเหมือนเดิม)
    function getDurability() {
        const value = gearDurabilityMin();
        return value === null ? 100 : value;
    }

    function isDead() {
        return !!(findButton(/^(?:Return to Camp|กลับค่าย|กลับไปที่ค่าย)(?=$|[\s(\d])/i));
    }

    function isAutoOn() {
        const label = vis('#sq button[data-a="autoT"]')?.querySelector('[data-f="afon"]');
        return !!(label && !label.hidden && label.getClientRects().length);
    }

    function getCurrentMap() {
        const el = queryFirstAcrossDocs('#sq [data-f="zone"], [data-f="zone"]');
        if (el && el.textContent.trim()) return el.textContent.trim();
        const hereRow = queryFirstAcrossDocs('.ol-map-row.here');
        if (hereRow) {
            return (hereRow.textContent || '').replace(/·\s*คุณอยู่ที่นี่.*$/i, '').replace(/\d+\s*คน$/i, '').trim();
        }
        return '';
    }

    // =========================================================
    // Wiki Map Reference (ดึงรายชื่อแมพจาก Wiki พร้อม timeout)
    // =========================================================
    let wikiCache = null;
    async function fetchWikiMaps() {
        if (wikiCache) return wikiCache;
        try {
            const controller = new AbortController();
            const timer = setTimeout(() => controller.abort(), 20000);
            const res = await fetch(CONFIG.wikiDataUrl, { credentials: 'same-origin', signal: controller.signal });
            if (!res.ok) {
                clearTimeout(timer);
                log(`Wiki HTTP ${res.status}`);
                return new Map();
            }
            const text = await res.text();
            clearTimeout(timer);

            let wiki;
            try {
                wiki = JSON.parse(text.slice(text.indexOf('{'), text.lastIndexOf('}') + 1));
            } catch (_) {
                wiki = new Function('window', text + ';return window.WIKI')({});
            }
            if (!Array.isArray(wiki?.maps)) throw new Error('ไม่พบ maps[] ในไฟล์ Wiki');

            const byId = new Map();
            for (const m of wiki.maps) {
                if (!m || typeof m.id !== 'string') continue;
                const nums = typeof m.lv === 'string' ? (m.lv.match(/\d+/g) || []).map(Number) : [];
                byId.set(m.id, {
                    id: m.id,
                    wikiName: m.n || '',
                    kind: m.kind || null,
                    parent: typeof m.parent === 'string' ? m.parent : '',
                    secret: !!m.secret,
                    minLevel: nums.length ? nums[0] : null,
                    maxLevel: nums.length > 1 ? nums[1] : (nums.length ? nums[0] : null),
                    levelText: nums.length ? (nums.length > 1 ? `${nums[0]}-${nums[1]}` : `${nums[0]}`) : null,
                    monsterIds: Array.isArray(m.mons) ? m.mons : []
                });
            }
            log(`โหลด Wiki สำเร็จ: ${byId.size} แมพ`);
            wikiCache = byId;
            return byId;
        } catch (err) {
            log(`Wiki fetch skipped: ${err.message}`);
            return new Map();
        }
    }

    // =========================================================
    // Map Scanner
    // =========================================================
    const MAP_WINDOW = '#sq [data-sq="map"]';

    function vis(selector, scope = document) {
        return [...scope.querySelectorAll(selector)].find(el =>
            el.getClientRects().length && getComputedStyle(el).visibility === 'visible');
    }

    async function waitFor(read, timeoutMs, error, intervalMs = 100) {
        const deadline = performance.now() + timeoutMs;
        do {
            const result = read();
            if (result) return result;
            await sleep(intervalMs);
        } while (performance.now() < deadline);
        throw new Error(error);
    }

    const mapWindow = () => vis(MAP_WINDOW);
    const exactKey = v => (v || '').toLowerCase().replace(/[‘’]/g, "'").replace(/\s+/g, ' ').trim();

    function mapLabelName(label) {
        return (label || '')
            .replace(/(?:\s*·\s*|\s+)(?:No monsters|ไม่มีมอนสเตอร์)\s*$/iu, '')
            .replace(/\s*·\s*(?:Lv\b|Safe\b).*|\s+Lv\s*\d+.*$/is, '')
            .trim();
    }

    function pinName(button) {
        const label = button.querySelector('.mw-tag b')?.textContent ||
            button.getAttribute('aria-label') || button.title || button.textContent;
        return mapLabelName(label);
    }

    const regionTab = (map, id) => [...map.querySelectorAll('button.tab[data-r]')]
        .find(b => b.dataset.r === id && b.getClientRects().length);

    const mapPins = map => [...map.querySelectorAll('button.mw-pin[data-map]')]
        .filter(b => !b.disabled && b.getClientRects().length);

    const dungeonButtons = map => [...map.querySelectorAll('[data-f="info"] button[data-map]')]
        .filter(b => b.getClientRects().length && !b.disabled);

    async function openWorldMap() {
        const existing = mapWindow();
        if (existing) return existing;

        const selector = '#sq button[data-a="M"]';
        if (!vis(selector)) {
            const menu = vis('#sq button[data-a="menu"]');
            if (!menu) throw new Error('ไม่พบเมนูเกม กรุณาเข้าเล่นก่อน');
            menu.click();
        }
        const item = await waitFor(() => vis(selector), 2500, 'ไม่พบปุ่มแผนที่ (M) ในเมนูเกม');
        item.click();
        return waitFor(mapWindow, 3000, 'หน้าต่างแผนที่ไม่เปิด');
    }

    function closeWorldMap() {
        const map = mapWindow();
        const close = map && (vis('button[data-sqb="close"][aria-label="Close"]', map) ||
            vis('button[data-sqb="close"]', map));
        if (!close || close.disabled) return false;
        const handled = !close.dispatchEvent(new MouseEvent('mousedown', {
            bubbles: true, cancelable: true, button: 0, buttons: 1
        }));
        if (!handled && mapWindow() === map && close.isConnected) close.click();
        return true;
    }

    async function openMapDetails(map, button) {
        const expected = pinName(button);
        const wanted = exactKey(expected);
        if (button.disabled) throw new Error('เลือกแผนที่ไม่ได้ · ' + expected);
        button.click();
        return waitFor(() => {
            if (mapWindow() !== map) throw new Error('แผนที่ถูกปิดระหว่างสแกน');
            const heading = map.querySelector('[data-f="info"] > :first-child > .th');
            if (!heading) return null;
            const name = mapLabelName([...heading.childNodes]
                .filter(n => n.nodeType === 3).map(n => n.textContent).join(''));
            return exactKey(name) === wanted ? name : null;
        }, 2500, 'รายละเอียดแผนที่ยังไม่ขึ้น · ' + expected, 50);
    }

    function readMapStats(map) {
        const tags = [...map.querySelectorAll('[data-f="info"] > :first-child .tag')]
            .map(t => t.textContent.trim());
        const range = tags.map(t => t.match(/^(?:Lv\.?|เลเวล)\s*(\d+(?:\s*[-–—]\s*\d+|\+)?)/i)?.[1]).find(Boolean);
        const percent = tags.map(t => t.match(/^EXP\s+(?:here|ที่นี่)\s*(\d+(?:\.\d+)?)\s*%$/i)?.[1]).find(Boolean);
        let fit = null;
        if (tags.some(t => /^(?:Level fits you right now|เลเวลเหมาะกับเราตอนนี้)$/i.test(t))) fit = 'fit';
        else if (tags.some(t => /^(?:Monsters still outclass you|มอนยังเก่งกว่าเราไป)$/i.test(t))) fit = 'hard';
        else if (tags.some(t => /^(?:Too easy, low EXP|ง่ายไปแล้ว EXP น้อย)$/i.test(t))) fit = 'easy';

        const nums = range ? range.match(/\d+/g).map(Number) : [];
        const minLevel = nums.length ? nums[0] : null;
        const maxLevel = nums.length > 1 ? nums[1] : minLevel;
        return {
            level: minLevel,
            maxLevel,
            levelText: range ? range.replace(/\s*[-–—]\s*/, '-') : null,
            expPct: percent === undefined ? null : Math.round(Number(percent)),
            fit
        };
    }

    function readWarpState(map, id) {
        const button = vis(`button[data-warp="${CSS.escape(id)}"]`, map);
        if (!button) return { canWarp: false, warpReady: false, warpPrice: null };
        const text = button.innerText.trim().replace(/\s+/g, ' ');
        const price = text.match(/^(?:Warp|วาร์ป)\s*·?\s*(\d+(?:,\d{3})*|Free|ฟรี)$/i)?.[1] ?? null;
        const enabled = !button.disabled && button.getAttribute('aria-disabled') !== 'true';
        return { canWarp: price !== null, warpReady: price !== null && enabled, warpPrice: price };
    }

    // ช่วงเลเวลมอนที่ถือว่า "ใกล้เลเวลตัวละคร" ในโหมดสแกนเร็ว · แมพนอกช่วงนี้ไม่ต้องเปิดดูรายละเอียดทีละแมพ
    const SCAN_BELOW = 15;
    const SCAN_ABOVE = 12;

    // options.full   = true: สแกนทุกแมพ (ช้า)
    // options.cached = ผลสแกนเดิม: ใช้ข้ามแมพที่สแกนไว้แล้วที่เลเวลตัวละครเท่าเดิม และเก็บค่าเดิมของแมพที่ไม่ได้เปิดอ่าน
    // EXP% / ความเหมาะสม ขึ้นกับเลเวลตัวละคร จึงอ่านใหม่เฉพาะแมพที่เลเวลใกล้ตัวและยังไม่เคยอ่านที่เลเวลนี้
    async function scanMaps(options) {
        if (STATE.scanning) {
            log('กำลังสแกนอยู่แล้ว');
            return [];
        }

        STATE.scanning = true;
        let map = null;
        let wasOpen = false;
        let originalRegion;
        try {
            const nc = window.NC;
            const cachedList = (Array.isArray(options?.cached) ? options.cached : [])
                .filter(m => m && typeof m.mapId === 'string' && (!nc?.MAPS || nc.MAPS[m.mapId]));
            const fullScan = !!options?.full || cachedList.length === 0;
            const playerLv = getPlayerLevel();
            log(fullScan ? 'เริ่มสแกนแมพ (ทุกแมพ)...' : 'เริ่มสแกนแมพ (เฉพาะแมพใกล้เลเวลตัวละคร)...');
            updateStatus('กำลังโหลดข้อมูลแมพ...');

            const wikiById = await fetchWikiMaps();
            const wikiByName = new Map([...wikiById.values()].map(w => [exactKey(w.wikiName), w]));
            const childrenOf = new Map();   // แมพแม่ -> ดันเจี้ยนลูก (จาก Wiki)
            for (const w of wikiById.values()) {
                if (!w.parent) continue;
                if (!childrenOf.has(w.parent)) childrenOf.set(w.parent, []);
                childrenOf.get(w.parent).push(w.id);
            }

            const cachedById = new Map(cachedList.map(m => [m.mapId, m]));
            const inWindow = id => {
                const w = wikiById.get(id);
                if (!w || w.minLevel === null || playerLv === null) return true;   // ไม่รู้เลเวล -> อ่านไว้ก่อน
                return w.minLevel <= playerLv + SCAN_ABOVE && (w.maxLevel ?? w.minLevel) >= playerLv - SCAN_BELOW;
            };
            const upToDate = id => {
                const c = cachedById.get(id);
                return !!c && playerLv !== null && c.scanLevel === playerLv;
            };
            // แมพนี้เองต้องอ่านรายละเอียดใหม่ไหม
            const wanted = id => {
                const w = wikiById.get(id);
                if (w && !w.monsterIds.length) return false;   // Wiki ว่าไม่มีมอนสเตอร์ = ไม่ใช่แมพฟาร์ม
                return inWindow(id) && !upToDate(id);
            };
            // ต้องเปิดหน้ารายละเอียดไหม (รวมกรณีแมพลูกต้องเข้าผ่านแมพแม่)
            const needsOpen = (id, depth = 0) => fullScan || wanted(id) ||
                (depth < 5 && (childrenOf.get(id) || []).some(c => needsOpen(c, depth + 1)));

            const finalize = (entry, openedNow) => {
                const wiki = wikiById.get(entry.mapId) || wikiByName.get(exactKey(entry.name)) || null;
                const level = entry.level ?? wiki?.minLevel ?? null;
                const maxLevel = entry.maxLevel ?? wiki?.maxLevel ?? level;
                const levelText = entry.levelText ?? wiki?.levelText ?? null;

                let fit = entry.fit;
                if (!fit && playerLv !== null && level !== null) {
                    const upper = maxLevel ?? level;
                    if (playerLv >= level - 5 && playerLv <= upper + 8) fit = 'fit';
                    else if (playerLv < level - 5) fit = 'hard';
                    else fit = 'easy';
                }
                const canWarp = entry.canWarp ?? false;
                const hub = canWarp ? null : findWarpHub(entry.mapId);
                return {
                    name: entry.name,
                    region: entry.region,
                    regionId: entry.regionId,
                    mapId: entry.mapId,
                    path: entry.path,
                    level, maxLevel, levelText,
                    expPct: entry.expPct ?? null,
                    fit: fit ?? null,
                    locked: false,
                    canFarm: fit !== 'hard',
                    canWarp,
                    warpReady: entry.warpReady ?? false,
                    warpPrice: entry.warpPrice ?? null,
                    inWiki: !!wiki,
                    hubId: hub?.id || null,
                    hubName: hub?.name || null,
                    hubHops: hub ? hub.hops : null,
                    hubFare: hub ? hub.fare : null,
                    wikiName: wiki?.wikiName || null,
                    secret: wiki?.secret || false,
                    monsterIds: wiki?.monsterIds || [],
                    scanLevel: openedNow ? playerLv : (entry.scanLevel ?? null)
                };
            };

            const found = new Map();    // mapId -> อ่านจากหน้ารายละเอียดจริง
            const listed = new Map();   // mapId -> รายการย่อ (ไม่ได้เปิดอ่าน ใช้เมื่อยังไม่มีผลสแกนเดิม)
            let opened = 0;
            let skipped = 0;

            const finish = baseEntries => {
                const merged = new Map();
                for (const c of cachedList) merged.set(c.mapId, c);
                for (const [id, e] of listed) if (!merged.has(id)) merged.set(id, finalize(e, false));
                for (const [id, e] of baseEntries) merged.set(id, finalize(e, true));
                if (!merged.size) throw new Error('ไม่พบแผนที่ที่มีมอนสเตอร์');

                let finalMaps = [...merged.values()];
                const live = refreshMaps(finalMaps);   // สถานะวาร์ป/ทางลัดล่าสุดจากเกม (ครบทุกแมพโดยไม่ต้องเปิดดูทีละอัน)
                if (live.ok) finalMaps = live.maps;
                return finalMaps;
            };

            const report = finalMaps => {
                log(`สแกนเสร็จ: รวม ${finalMaps.length} แมพ · เปิดอ่านใหม่ ${opened} · ข้าม ${skipped} (ตรง Wiki ${finalMaps.filter(m => m.inWiki).length})`);
                STATE.lastMaps = finalMaps;
                notify('AUTO_FARM_MAPS', { maps: finalMaps, error: null });
                updateStatus('สแกนเสร็จ');
                return finalMaps;
            };

            // ไม่ต้องเปิดแผนที่เลย (เหลือแค่อัปเดตสถานะวาร์ป) เมื่อ
            //  - ทุกแมพที่เลเวลใกล้ตัวมีผลสแกนที่เลเวลนี้แล้ว และ
            //  - ทุกแมพฟาร์มใน Wiki มีอยู่ในรายการเดิมแล้ว (ไม่มีแมพใหม่ที่ยังไม่เคยเก็บ)
            if (!fullScan && wikiById.size > 0 &&
                ![...wikiById.values()].some(w => !w.secret &&
                    (needsOpen(w.id) || (w.monsterIds.length > 0 && !cachedById.has(w.id))))) {
                log('ผลสแกนเดิมยังใช้ได้ (เลเวลตัวละครไม่เปลี่ยน) · ไม่ต้องเปิดแผนที่');
                return report(finish(new Map()));
            }

            updateStatus('กำลังเปิดแผนที่โลก...');
            wasOpen = !!mapWindow();
            map = await openWorldMap();
            if (!wasOpen) await sleep(250);   // รอให้หมุดของภูมิภาคที่เปิดอยู่นิ่ง ก่อนเริ่มอ่าน (กันอ่านหมุดค้างของภูมิภาคก่อนหน้า)
            originalRegion = vis('button.tab.on[data-r]', map)?.dataset.r;

            const regions = [...map.querySelectorAll('button.tab[data-r]')]
                .filter(b => b.getClientRects().length)
                .map(b => ({ id: b.dataset.r, group: b.innerText.trim() }));
            if (!regions.length) throw new Error('ไม่พบแท็บภูมิภาคในแผนที่โลก');

            for (const region of regions) {
                try {
                    if (mapWindow() !== map) throw new Error('แผนที่ถูกปิดระหว่างสแกน');
                    updateStatus(`สแกนโซน ${region.group || region.id}...`);
                    const tab = regionTab(map, region.id);
                    const alreadyOn = !!tab?.classList.contains('on');
                    if (!alreadyOn) {
                        tab?.click();
                        await waitFor(() => regionTab(map, region.id)?.classList.contains('on'), 2500, 'เปิดภูมิภาคไม่ได้');
                        await sleep(300);   // รอหมุดของภูมิภาคใหม่แทนที่ของเดิม
                    }
                    const pins = await waitFor(() => {
                        const p = mapPins(map);
                        return p.length && p;
                    }, 2500, 'อ่านแผนที่ในภูมิภาคไม่ได้');

                    const visited = new Set();
                    const regionName = region.group || region.id;

                    // รายการย่อของแมพที่ไม่ได้เปิดอ่าน (ไม่ใส่ถ้า Wiki บอกว่าไม่มีมอนสเตอร์)
                    const skeleton = (id, name, path) => {
                        if (found.has(id) || listed.has(id)) return;
                        const w = wikiById.get(id);
                        if (w && !w.monsterIds.length) return;
                        listed.set(id, { name, region: regionName, regionId: region.id, mapId: id, path });
                    };

                    const reselect = async path => {
                        const pin = await waitFor(
                            () => mapPins(map).find(p => p.dataset.map === path[0]), 3000, 'ไม่พบหมุดแมพ');
                        await openMapDetails(map, pin);
                        for (const id of path.slice(1)) {
                            const d = await waitFor(
                                () => dungeonButtons(map).find(b => b.dataset.map === id), 2500, 'ไม่พบทางเข้าดันเจี้ยน');
                            await openMapDetails(map, d);
                        }
                    };

                    const readBranch = async (button, parents) => {
                        const id = button.dataset.map;
                        const name = await openMapDetails(map, button);
                        visited.add(id);
                        opened++;
                        const path = [...parents, id];
                        if (vis('button[data-go="drops"]', map)) {
                            found.set(id, {
                                name, region: regionName, regionId: region.id, mapId: id, path,
                                ...readMapStats(map), ...readWarpState(map, id)
                            });
                        }
                        const children = dungeonButtons(map).map(c => ({ id: c.dataset.map, label: pinName(c) }));
                        let parentOpen = true;
                        for (const child of children) {
                            if (visited.has(child.id)) continue;
                            if (!needsOpen(child.id)) {
                                visited.add(child.id);
                                skipped++;
                                skeleton(child.id, child.label, [...path, child.id]);
                                continue;
                            }
                            if (!parentOpen) await reselect(path);
                            const childButton = dungeonButtons(map).find(c => c.dataset.map === child.id);
                            if (!childButton) continue;
                            await readBranch(childButton, path);
                            parentOpen = false;
                        }
                    };

                    for (const { dataset: { map: id } } of pins) {
                        if (visited.has(id)) continue;
                        const pin = mapPins(map).find(b => b.dataset.map === id);
                        if (!pin) continue;
                        if (!needsOpen(id)) {
                            visited.add(id);
                            skipped++;
                            skeleton(id, pinName(pin), [id]);
                            continue;
                        }
                        try { await readBranch(pin, []); }
                        catch (e) {
                            if (!mapWindow()) throw e;
                            log(`ข้ามหมุด ${id}: ${e.message}`);
                        }
                    }
                } catch (e) {
                    if (!mapWindow()) throw e;
                    log(`ข้ามโซน ${region.group || region.id}: ${e.message}`);
                }
            }

            return report(finish(found));
        } catch (err) {
            log(`Scan failed: ${err.message}`);
            notify('AUTO_FARM_MAPS', { maps: [], error: err.message });
            updateStatus('สแกนล้มเหลว');
            return [];
        } finally {
            try {
                if (map && mapWindow() === map) {
                    if (wasOpen) regionTab(map, originalRegion)?.click();
                    else closeWorldMap();
                }
            } catch (_) { }
            STATE.scanning = false;
        }
    }

    // =========================================================
    // Farm run: เลือกแมพ -> วาร์ป (ถ้าไม่ได้ก็เดิน) -> เปิด AUTO -> คอยเช็กน้ำหนัก/เลือด/ความทนทาน
    // =========================================================
    class StopFarm extends Error { }
    class CharacterDown extends Error { }
    let farmToken = 0;
    const FOREST_CAMP_ZONE = /^(Forest Camp|Campfire Yard|Market Square|Guild Yard|Training Yard|Meeting Yard|Stargazing Hill|ค่ายกลางป่า|ลานตลาด|ลานกองไฟ)$/i;
    const CAMP_TARGET = { name: 'Forest Camp', mapId: 'camp', regionId: 'woods', path: ['camp'] };

    function checkRun() {
        if (!STATE.running || STATE.runToken !== farmToken) throw new StopFarm('stopped');
        if (isDead()) throw new CharacterDown('ตัวละครล้ม');
    }

    const runWait = (read, timeoutMs, error, intervalMs = 150) =>
        waitFor(() => { if (!STATE.running) throw new StopFarm('stopped'); return read(); }, timeoutMs, error, intervalMs);

    async function pause(ms) {
        const end = performance.now() + ms;
        while (performance.now() < end) {
            if (!STATE.running) throw new StopFarm('stopped');
            await sleep(Math.min(250, end - performance.now()));
        }
    }

    function press(el, error) {
        if (!el || el.disabled || el.getAttribute('aria-disabled') === 'true') throw new Error(error);
        realClick(el);
    }

    const gameWin = key => vis(`#sq [data-sq="${key}"]`);
    const SHOP_KEYS = ['shop', 'shopbag', 'store'];
    const hudAuto = () => vis('#sq button[data-a="autoT"]');
    const gameMapId = () => window.NC?.game?.mapId || null;
    const zoneName = () => vis('#sq [data-f="zone"]')?.textContent.trim() || '';
    const inCamp = () => gameMapId() === 'camp' || FOREST_CAMP_ZONE.test(zoneName());
    const weightPrompt = () => vis('#sq [data-sq="premstop"] button[data-pjs="walk"]');
    const gameButtonBy = (pattern, scope = document) =>
        [...scope.querySelectorAll('button')].find(b => b.getClientRects().length &&
            getComputedStyle(b).visibility === 'visible' && pattern.test(b.innerText.trim()));

    async function openGameWindow(action, key) {
        if (gameWin(key)) return gameWin(key);
        const selector = `#sq button[data-a="${action}"]`;
        if (!vis(selector)) press(vis('#sq button[data-a="menu"]'), 'ไม่พบเมนูเกม กรุณาเข้าเล่นก่อน');
        const item = await runWait(() => vis(selector), 2500, 'ไม่พบปุ่มในเมนูเกม (' + action + ')');
        press(item, 'เปิดเมนูเกมไม่ได้');
        return runWait(() => gameWin(key), 3000, 'หน้าต่างเกมไม่เปิด (' + key + ')');
    }

    function closeGameWindow(key) {
        const win = gameWin(key);
        const close = win && vis('[data-sqb="close"]', win);
        if (close) {
            const handled = !close.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, button: 0, buttons: 1 }));
            if (!handled && close.isConnected && gameWin(key) === win) close.click();
        }
    }

    async function ensureAutoOff() {
        if (!isAutoOn()) return;
        press(hudAuto(), 'หยุด AUTO ไม่ได้');
        await runWait(() => !isAutoOn(), 2500, 'เกมยังไม่หยุด AUTO');
    }

    async function selectMapEntry(map, target) {
        const path = Array.isArray(target.path) && target.path.length ? target.path : [target.mapId];
        if (target.regionId && !regionTab(map, target.regionId)?.classList.contains('on')) {
            const tab = regionTab(map, target.regionId);
            if (tab) {
                tab.click();
                await runWait(() => regionTab(map, target.regionId)?.classList.contains('on'), 2500, 'เปิดภูมิภาคไม่ได้');
                await pause(300);
            }
        }
        const pin = await runWait(() => mapPins(map).find(p => p.dataset.map === path[0]), 3000,
            'ไม่พบหมุดแมพ ' + target.name + ' ในแผนที่');
        await openMapDetails(map, pin);
        for (const id of path.slice(1)) {
            const child = await runWait(() => dungeonButtons(map).find(b => b.dataset.map === id), 2500,
                'ไม่พบทางเข้า ' + id);
            await openMapDetails(map, child);
        }
        return path[path.length - 1];
    }

    // ---- วาร์ป: ส่งคำสั่งเข้าเกมตรง ๆ · ลอง 3 รอบก่อนจะเดิน ----
    const WARP_ROUNDS = 3;
    const WARP_TEMP_REFUSAL = /^(?:character cannot travel|ตอนนี้ย้ายแมพไม่ได้ ลองใหม่อีกครั้ง)[.!]?$/i;
    let travelTemplate = null;
    let ownSend = false;

    function ensureTravelSniffer(world) {
        if (world.__autoFarmSniffer) return;
        const original = world.send;
        world.send = function (action, ...rest) {
            try {
                if (!ownSend && action?.action === 'travel' && typeof action.mapId === 'string') {
                    travelTemplate = JSON.parse(JSON.stringify(action));
                    const extra = Object.keys(travelTemplate).filter(k => k !== 'action' && k !== 'mapId');
                    log('จำรูปแบบคำสั่งวาร์ปแล้ว' + (extra.length ? ' (มีฟิลด์เพิ่ม: ' + extra.join(', ') + ')' : ''));
                }
            } catch (_) { }
            return original.call(this, action, ...rest);
        };
        world.__autoFarmSniffer = true;
    }

    function hpRatio() {
        const m = vis('#sq [data-f="hpt"]')?.textContent.trim().match(/^(\d[\d,]*)\s*\/\s*(\d[\d,]*)$/);
        if (!m) return null;
        const max = Number(m[2].replaceAll(',', ''));
        return max > 0 ? Number(m[1].replaceAll(',', '')) / max : null;
    }

    function getHpPct() {
        const ratio = hpRatio();
        if (ratio === null || !Number.isFinite(ratio)) return 100;
        return ratio * 100;
    }

    function isHpLow() {
        const limit = Number(CONFIG.lowHpPct);
        if (!Number.isFinite(limit) || limit <= 0) return false;
        const m = vis('#sq [data-f="hpt"]')?.textContent.trim().match(/^(\d[\d,]*)\s*\/\s*(\d[\d,]*)$/);
        if (!m) return false;
        const max = Number(m[2].replaceAll(',', ''));
        if (max <= 0) return false;
        return (Number(m[1].replaceAll(',', '')) / max) * 100 < limit;
    }

    function hpReadyPct() {
        const v = Number(CONFIG.standUpHpPct);
        return Number.isFinite(v) ? Math.min(100, Math.max(1, v)) : 100;
    }

    // รอจนเลือดถึงเกณฑ์ที่ตั้งไว้ (ไม่ต้องเต็ม 100% เพราะพาสซิฟบางตัวทำให้เลือดลดตลอดเวลา)
    async function waitHpFull(label, maxMs = 90000) {
        const end = performance.now() + maxMs;
        for (; ;) {
            checkRun();
            const ratio = hpRatio();
            const need = Math.min(hpReadyPct(), 99.9);
            if (ratio === null || ratio * 100 >= need) return;
            if (performance.now() >= end) { log('รอเลือดถึง ' + hpReadyPct() + '% เกินเวลา · วาร์ปต่อ'); return; }
            updateStatus('รอเลือดถึง ' + hpReadyPct() + '% ก่อนวาร์ปไป ' + label + ' · HP ' + vis('#sq [data-f="hpt"]').textContent.trim());
            await pause(500);
        }
    }

    async function directWarp(id) {
        const world = window.NC?.OnlineWorld;
        if (!world || typeof world.send !== 'function') return 'unavailable';
        ensureTravelSniffer(world);

        const command = travelTemplate ? { ...travelTemplate, mapId: id } : { action: 'travel', mapId: id };
        let state = 'pending';
        const canWatch = typeof world.refusalOf === 'function' && Array.isArray(world.eventHooks);
        const onResult = event => {
            try { if (!world.refusalOf(command, event)) return; } catch (_) { return; }
            state = WARP_TEMP_REFUSAL.test(String(event?.message || '').trim()) ? 'temporary-refusal' : 'refused';
        };
        if (canWatch) world.eventHooks.push(onResult);
        try {
            ownSend = true;
            try { world.send(command); } finally { ownSend = false; }
            const deadline = performance.now() + 10000;
            while (performance.now() < deadline) {
                if (!STATE.running) throw new StopFarm('stopped');
                if (gameMapId() === id && !window.NC?.game?.warping) return 'arrived';
                if (state !== 'pending') return state;
                await sleep(150);
            }
            return gameMapId() === id ? 'arrived' : 'no-effect';
        } finally {
            if (canWatch) {
                const i = world.eventHooks.indexOf(onResult);
                if (i >= 0) world.eventHooks.splice(i, 1);
            }
        }
    }

    async function warpViaMapWindow(target, id) {
        const map = await openWorldMap();
        try {
            const selected = await selectMapEntry(map, target);
            const offer = () => {
                const panel = mapWindow();
                const b = panel && vis(`button[data-warp="${CSS.escape(selected)}"]`, panel);
                return b && !b.disabled && b.getAttribute('aria-disabled') !== 'true' &&
                    /^(?:Warp|วาร์ป)\s*·?\s*(?:\d+(?:,\d{3})*|Free|ฟรี)$/i.test(b.innerText.trim()) && b;
            };
            let button = offer();
            if (!button) {
                try { button = await runWait(offer, 1500, 'x'); }
                catch (e) { if (e instanceof StopFarm) throw e; button = null; }
            }
            if (!button) return 'refused';
            updateStatus('วาร์ปผ่านแผนที่ · ' + button.innerText.trim().replace(/\s+/g, ' '));
            press(button, 'กดวาร์ปไม่ได้');
            try {
                await runWait(() => gameMapId() === id, 10000, 'วาร์ปยังไม่ถึง');
                return 'arrived';
            } catch (e) {
                if (e instanceof StopFarm) throw e;
                return 'no-effect';
            }
        } finally {
            try { if (mapWindow()) closeWorldMap(); } catch (_) { }
        }
    }

    async function tryWarp(target, id, { requireFullHp = true } = {}) {
        for (let round = 1; round <= WARP_ROUNDS; round++) {
            if (requireFullHp) {
                await waitHpFull(target.name);
            }
            updateStatus(`กำลังวาร์ปไป ${target.name} (รอบ ${round}/${WARP_ROUNDS})`);
            let outcome = await directWarp(id);
            if (outcome === 'no-effect' || outcome === 'unavailable') {
                try { outcome = await warpViaMapWindow(target, id); }
                catch (e) {
                    if (e instanceof StopFarm || e instanceof CharacterDown) throw e;
                    log('วาร์ปผ่านแผนที่ไม่สำเร็จ: ' + e.message);
                    outcome = 'refused';
                }
            }
            // inCamp() ใช้ยืนยันได้เฉพาะเมื่อปลายทางคือแคมป์ (ถ้าวาร์ปจากแคมป์ไปแมพอื่นแล้วยังอยู่แคมป์ = ยังไม่สำเร็จ)
            if (outcome === 'arrived' || (id === 'camp' && inCamp())) { await pause(600); return true; }
            log(`วาร์ปรอบ ${round}/${WARP_ROUNDS} ไม่สำเร็จ (${outcome})`);
            if (round < WARP_ROUNDS) await pause(outcome === 'temporary-refusal' ? 3000 : 2000);
        }
        return false;
    }

    async function walkToMap(target, id) {
        updateStatus('กำลังเดินไป ' + target.name);
        const map = await openWorldMap();
        const selected = await selectMapEntry(map, target);
        press(vis('button[data-go="drops"]', map), 'ไม่พบปุ่มรายละเอียดแมพ');
        await runWait(() => vis(`button[data-mdmap="${CSS.escape(selected)}"]`, map), 3000, 'ไม่พบหน้ารายละเอียดแมพที่จะเดินไป');
        const tab = vis(`button[data-mdmap="${CSS.escape(selected)}"]`, map);
        if (tab && !tab.classList.contains('on')) tab.click();
        const go = await runWait(() => gameButtonBy(/^(?:Go there|พาไปที่นั่น|ไปเลย)$/i, map), 3000, 'ไม่พบปุ่ม Go there');
        press(go, 'กดเดินไปไม่ได้');
        await pause(400);
        closeWorldMap();

        const deadline = performance.now() + 180000;
        while (performance.now() < deadline) {
            checkRun();
            if (gameMapId() === id || (id === 'camp' && inCamp())) { await pause(500); if (mapWindow()) closeWorldMap(); return; }
            if (mapWindow()) closeWorldMap();
            await pause(500);
        }
        throw new Error('ยังยืนยันว่าเดินถึง ' + target.name + ' ไม่ได้ (map=' + gameMapId() + ')');
    }

    // ---- ทางลัด: แมพที่วาร์ปตรงไม่ได้ -> หาแมพใกล้เคียงที่วาร์ปได้ แล้วเดินต่อ ----
    // ข้อมูลจากเกมโดยตรง (เหมือน travel.js): self.econ.visited[id] = เคยไปแล้ว · self.travel.costs[id] = ค่าวาร์ป
    // และ NC.MapRoute.pathTo(จาก, ถึง) = รายการแมพที่ต้องเดินผ่าน
    function warpTable() {
        const self = window.NC?.OnlineWorld?.snap?.self;
        const visited = self?.econ?.visited, costs = self?.travel?.costs;
        return visited && costs ? { visited, costs, coins: self.coins } : null;
    }

    function routeHops(from, to) {
        const steps = window.NC?.MapRoute?.pathTo?.(from, to);
        return Array.isArray(steps) && steps.length >= 2 && steps[0] === from && steps[steps.length - 1] === to
            ? steps.length - 1 : null;
    }

    // วาร์ปตรงไปแมพนี้ได้ไหม (อ่านสถานะสด ๆ จากเกม · null = เกมยังไม่ให้ข้อมูล)
    function liveWarp(id) {
        const table = warpTable();
        if (!table) return null;
        const fare = table.costs[id];
        return { unlocked: !!table.visited[id] && Number.isFinite(fare) && fare >= 0, fare };
    }

    // แมพที่วาร์ปได้และใกล้เป้าหมายที่สุด (นับจำนวนแมพที่ต้องเดินต่อ) · null ถ้าไม่มีทางลัดที่ดีกว่าเดินจากที่ยืนอยู่
    function findWarpHub(targetId) {
        const nc = window.NC, table = warpTable();
        if (!table || typeof nc?.MapRoute?.pathTo !== 'function') return null;

        let best = null;
        for (const id of Object.keys(table.costs)) {
            const fare = table.costs[id];
            if (id === targetId || !table.visited[id] || !Number.isFinite(fare) || fare < 0) continue;
            const map = nc.MAPS?.[id];
            if (!map || map.pvp || map.secret) continue;
            const hops = routeHops(id, targetId);
            if (hops === null) continue;
            if (!best || hops < best.hops || (hops === best.hops && fare < best.fare)) {
                best = { id, name: map.name || id, hops, fare };
            }
        }
        if (!best) return null;

        const here = gameMapId();
        const directHops = here ? routeHops(here, targetId) : null;
        best.directHops = directHops ?? Infinity;
        return best;
    }

    // ข้อมูลแมพ (ภูมิภาค/เส้นทางแม่) ของแมพทางลัด เพื่อใช้ fallback ผ่านหน้าต่างแผนที่ได้
    function hubTarget(hub) {
        const nc = window.NC;
        const path = [hub.id];
        let parent = nc?.MAPS?.[hub.id]?.parent;
        while (typeof parent === 'string' && parent && !path.includes(parent) && nc?.MAPS?.[parent]) {
            path.unshift(parent);
            parent = nc.MAPS[parent].parent;
        }
        return { name: hub.name, mapId: hub.id, path, regionId: nc?.MapWin?.regOf?.(path[0]) };
    }

    // ---- อัปเดตสถานะวาร์ปของแมพที่สแกนเก็บไว้ จากสถานะเกมโดยตรง (ไม่เปิดแผนที่ ไม่คลิกอะไร · เสี้ยววินาที) ----
    // รับรายการแมพจากผลสแกนเดิม แล้วคืนสำเนาที่แก้เฉพาะฟิลด์วาร์ป/ทางลัด · ส่วนเลเวล/EXP/ความเหมาะสมคงค่าจากการสแกนเต็ม
    function refreshMaps(maps) {
        const table = warpTable();
        if (!table || !Array.isArray(maps)) return { ok: false, maps: [] };
        const updated = maps.map(m => {
            const fare = table.costs[m.mapId];
            const unlocked = !!table.visited[m.mapId] && Number.isFinite(fare) && fare >= 0;
            const hub = unlocked ? null : findWarpHub(m.mapId);
            return {
                ...m,
                canWarp: unlocked,
                warpReady: unlocked && (!Number.isFinite(table.coins) || table.coins >= fare),
                warpPrice: unlocked ? (fare === 0 ? 'Free' : String(fare)) : null,
                hubId: hub?.id ?? null,
                hubName: hub?.name ?? null,
                hubHops: hub ? hub.hops : null,
                hubFare: hub ? hub.fare : null
            };
        });
        return { ok: true, maps: updated };
    }

    // ---- ไปยังแมพ: วาร์ปตรง -> (ไม่ได้) วาร์ปไปแมพทางลัดแล้วเดินต่อ -> (ไม่มี) เดินจากที่ยืนอยู่ ----
    async function goToMap(target, { allowWarp = true, requireFullHp = true } = {}) {
        const id = target.mapId || target.path?.[target.path.length - 1];
        if (gameMapId() === id || (id === 'camp' && inCamp())) return;

        if (allowWarp) {
            // ตัดสินจากสถานะสดของเกมก่อน (ถ้ายังไม่มีข้อมูลค่อยใช้ผลสแกน)
            const live = liveWarp(id);
            // กลับแคมป์ลองวาร์ปเสมอ (ถ้าเกมไม่ให้ก็มีรอบลองซ้ำแล้วเดินแทน) · แมพอื่นดูสถานะสดก่อน แล้วค่อยใช้ผลสแกน
            const warpable = id === 'camp' ? true : (live ? live.unlocked : target.canWarp !== false);

            if (warpable) {
                if (await tryWarp(target, id, { requireFullHp })) return;
                log('วาร์ปไม่ได้ครบ ' + WARP_ROUNDS + ' รอบ · เดินแทน');
            } else {
                const hub = findWarpHub(id);
                if (hub && hub.hops < hub.directHops) {
                    log(`${target.name} วาร์ปตรงไม่ได้ · วาร์ปไป ${hub.name} (${hub.fare}) แล้วเดินต่อ ${hub.hops} แมพ`);
                    if (!(await tryWarp(hubTarget(hub), hub.id, { requireFullHp }))) {
                        log('วาร์ปไป ' + hub.name + ' ไม่ได้ · เดินจากตรงนี้แทน');
                    }
                } else {
                    log(target.name + ' ยังไม่ปลดล็อกวาร์ป และไม่มีแมพใกล้เคียงที่วาร์ปแล้วใกล้กว่า · เดินแทน');
                }
            }
        }
        if (gameMapId() === id) return;
        await walkToMap(target, id);
    }

    // ---- ปุ่ม "พักฟื้น" (button[data-a="rest"]) เมื่ออยู่ในแคมป์ ----
    function findSitButton() {
        // เกมมีปุ่ม data-a="rest" 2 ตัว (ตัวแรก display:none) ต้องเลือกตัวที่มองเห็นอยู่
        const restBtn = vis('#sq button[data-a="rest"]') || vis('button[data-a="rest"]');
        if (restBtn && !restBtn.disabled && restBtn.getAttribute('aria-disabled') !== 'true') {
            return restBtn;
        }

        return queryAllAcrossDocs('button, [role="button"]').find(b => {
            if (!isVisible(b) || b.disabled || b.getAttribute('aria-disabled') === 'true') return false;
            const label = [
                b.innerText || '',
                b.textContent || '',
                b.getAttribute('aria-label') || '',
                b.title || ''
            ].join(' ').replace(/\s+/g, ' ').trim();
            return /^(?:พักฟื้น|Sit|Rest|นั่ง|นั่งพัก|พักผ่อน)(?:\b|\s|$)/i.test(label);
        });
    }

    // เกมเก็บสถานะนั่งไว้ที่ NC.game.player.sit (true = นั่ง, false = ยืน)
    const sitStateReliable = () => typeof window.NC?.game?.player?.sit === 'boolean' || typeof window.NC?.game?.player?.anim?.base === 'string';

    function isSittingState() {
        const baseAnim = String(window.NC?.game?.player?.anim?.base || '').toLowerCase();
        if (baseAnim === 'sit' || baseAnim === 'rest') return true;
        const sit = window.NC?.game?.player?.sit;
        if (typeof sit === 'boolean') return sit;
        const restBtn = queryFirstAcrossDocs('#sq button[data-a="rest"], button[data-a="rest"]');
        if (restBtn) {
            if (
                restBtn.classList.contains('on') ||
                restBtn.classList.contains('active') ||
                restBtn.classList.contains('is-active') ||
                restBtn.getAttribute('aria-pressed') === 'true' ||
                restBtn.dataset.active === '1'
            ) {
                return true;
            }
        }
        const player = window.NC?.game?.player;
        if (player && ['sit', 'sitting', 'resting', 'seated', 'isSitting', 'isResting'].some(k => player[k] === true || player[k] === 1)) return true;
        return Boolean(queryFirstAcrossDocs('#sq [data-f="sit"].on, #sq .sitting, [data-sitting="true"]'));
    }

    let lastSitPress = 0;
    async function tryPressSit() {
        if (isSittingState()) return true;
        // ปุ่มนี้สลับ นั่ง/ลุก · ถ้าอ่านสถานะจากหน้าจอไม่ได้ การกดซ้ำถี่ ๆ จะทำให้ลุกก่อนเลือดถึงเกณฑ์
        if (performance.now() - lastSitPress < (sitStateReliable() ? 3000 : 15000)) return true;
        const btn = findSitButton();
        if (!btn) return false;
        const label = (btn.getAttribute('aria-label') || btn.title || btn.innerText || 'พักฟื้น').trim();
        log('กดปุ่มนั่งฟื้นพลัง: ' + label);
        press(btn, 'กดปุ่มพักฟื้นไม่ได้');
        lastSitPress = performance.now();
        await pause(300);
        return true;
    }

    // ลุกขึ้นเมื่อเลือดถึงเกณฑ์ (ทำเฉพาะเมื่ออ่านออกว่ากำลังนั่งอยู่จริง ไม่งั้นการกดจะกลายเป็นนั่งซ้ำ)
    async function tryStandUp() {
        if (!isSittingState()) return;
        const btn = findSitButton();
        if (!btn) return;
        log('เลือดถึงเกณฑ์แล้ว · ลุกขึ้น');
        press(btn, 'กดลุกไม่ได้');
        lastSitPress = performance.now();
        await pause(300);
    }

    // ---- กลับแคมป์ทันทีเมื่อเลือดต่ำกว่า % แล้วกดปุ่มพักฟื้น ----
    async function lowHpTrip(farmTarget) {
        const pct = Math.round(getHpPct());
        const lowPct = Number(CONFIG.lowHpPct);
        const standPct = Math.min(100, Math.max(hpReadyPct(), lowPct + 1));
        log(`เลือดต่ำกว่าเกณฑ์ (${pct}% < ${lowPct}%) · กำลังกลับแคมป์ · จะลุกเมื่อถึง ${standPct}%`);
        await ensureAutoOff();
        lastSitPress = 0;

        if (!inCamp()) {
            updateStatus(`เลือดต่ำ (${pct}%) · กำลังกลับแคมป์`);
            await goToMap(CAMP_TARGET, { allowWarp: true, requireFullHp: false });
        }

        await tryPressSit();

        const deadline = performance.now() + 120000;
        let nextSitTry = performance.now() + 3000;
        let reached = false;
        while (performance.now() < deadline) {
            checkRun();
            const curPct = getHpPct();
            if (curPct >= standPct || curPct >= 99.9) { reached = true; break; }
            if (performance.now() >= nextSitTry) {
                await tryPressSit();
                nextSitTry = performance.now() + (sitStateReliable() ? 1500 : 4000);
            }
            const hpTxt = vis('#sq [data-f="hpt"]')?.textContent.trim() || `${Math.round(curPct)}%`;
            updateStatus(`อยู่ในแคมป์ (พักฟื้น) · HP ${hpTxt} · ลุกที่ ${standPct}%`);
            await pause(500);
        }

        if (!reached) log(`รอเลือดถึง ${standPct}% เกินเวลา · ไปต่อ`);
        await tryStandUp();
        if (farmTarget) updateStatus(`เลือด ${Math.round(getHpPct())}% · กลับไป ${farmTarget.name}`);
    }

    async function startFarming() {
        updateStatus('กำลังเปิด AUTO');
        const panel = await openGameWindow('auto', 'auto');
        const control = selector => { const w = gameWin('auto'); return w && vis(selector, w); };
        if (panel.querySelector('[data-f="cols"]') && !vis('[data-f="cols"]', panel)) {
            press(vis('button[data-sqb="fold"]', panel), 'ขยายหน้าต่าง Auto Farm ไม่ได้');
        }
        const rangeSel = '[data-af][data-range="map"]';
        const rangeBtn = await runWait(() => control(rangeSel), 3500, 'ไม่พบตัวเลือก Whole Map');
        if (!control(rangeSel + '.on')) press(rangeBtn, 'เลือก Whole Map ไม่ได้');
        await runWait(() => control(rangeSel + '.on'), 2500, 'เกมยังไม่เลือก Whole Map');

        const all = await runWait(() => control('[data-mon]') && control('button[data-af][data-all="on"]:enabled'),
            3500, 'เกมยังไม่แสดงรายการมอนสเตอร์');
        press(all, 'เลือกมอนสเตอร์ทั้งหมดไม่ได้');
        await runWait(() => {
            const mons = [...(gameWin('auto')?.querySelectorAll('[data-mon]') || [])];
            return mons.length && mons.every(m => m.querySelector('.ck.on'));
        }, 2500, 'เกมยังเลือกมอนสเตอร์ไม่ครบ');

        const start = await runWait(() => control('button[data-p3="go"]:enabled'), 3500, 'ปุ่ม Start Farming ยังใช้งานไม่ได้');
        press(start, 'กด Start Farming ไม่ได้');
        await runWait(isAutoOn, 3500, 'เกมไม่ได้เริ่ม AUTO');
        closeGameWindow('auto');
        await runWait(() => !gameWin('auto'), 2500, 'ปิดหน้าต่าง Auto Farm ไม่สำเร็จ');
    }

    // ---- เดินไปหาลุงโกโก้ก่อน แล้วค่อยกดปุ่มขายวัสดุทั้งหมด ----
    const readNum = s => { const n = Number(String(s ?? '').replaceAll(',', '')); return Number.isFinite(n) ? n : null; };
    const shopWin = () => gameWin('shop');

    async function walkToUncleCoco(shop) {
        const walkCocoBtn = () => {
            const s = shopWin() || shop;
            if (!s) return null;
            return vis('button[data-walk="1"]', s) ||
                gameButtonBy(/พาเดินไปหาลุงโกโก้|Walk to Uncle Coco|พาไป.*ลุงโกโก้/i, s);
        };

        const btn = walkCocoBtn();
        if (!btn) return;

        updateStatus('กำลังเดินไปหาลุงโกโก้...');
        log('กดปุ่มเดินไปหาลุงโกโก้: ' + (btn.innerText || '').trim());
        press(btn, 'กดเดินไปหาลุงโกโก้ไม่ได้');
        await runWait(() => {
            const s = shopWin();
            return Boolean(s && !walkCocoBtn());
        }, 150000, 'ยังเดินไปไม่ถึงร้านลุงโกโก้', 400);
        await pause(400);
    }

    const sellTrip = () => withHiddenWindows(SHOP_KEYS, sellTripCore);

    async function sellTripCore() {
        await ensureAutoOff();
        if (!inCamp()) {
            updateStatus('กำลังกลับค่ายเพื่อขาย');
            await goToMap(CAMP_TARGET, { requireFullHp: false });
        }

        updateStatus('กำลังเปิดหน้าร้านลุงโกโก้');
        const shop = await openGameWindow('B', 'shop');
        const sellTab = vis('button[data-tab="sell"]', shop);
        if (sellTab && !sellTab.classList.contains('on')) {
            press(sellTab, 'เปิดแท็บขายไม่ได้');
            await pause(300);
        }

        await walkToUncleCoco(shop);

        const shopReady = await openGameWindow('B', 'shop');
        const sellTabReady = vis('button[data-tab="sell"]', shopReady);
        if (sellTabReady && !sellTabReady.classList.contains('on')) {
            press(sellTabReady, 'เปิดแท็บขายไม่ได้');
            await pause(250);
        }

        const sellAll = () => {
            const s = shopWin();
            return s && vis('button[data-sellall="1"], button[data-sellall]', s);
        };
        const amountOf = b => readNum(b?.innerText.match(/([\d,]+)\s*$/)?.[1]);

        const sale = await runWait(() => {
            const b = sellAll();
            return b && !b.disabled && b;
        }, 60000, 'ปุ่มขายวัสดุทั้งหมดยังไม่พร้อมใช้งาน', 300);

        const amount = amountOf(sale);
        if (!amount) throw new Error('ร้านแสดงยอดขายเป็น 0 กรุณาตรวจวัสดุหรือฝากของในคลัง');

        const before = getWeight();
        updateStatus('กำลังกดขายวัสดุทั้งหมด (' + amount.toLocaleString() + ' เหรียญ)');
        press(sale, 'กดปุ่มขายวัสดุทั้งหมดไม่ได้');

        const confirm = await runWait(() => {
            const b = sellAll();
            return b && !b.disabled && /Press again|กดอีกครั้ง|กดซ้ำ/i.test(b.innerText) && amountOf(b) === amount && b;
        }, 2000, 'เกมไม่แสดงปุ่มยืนยันการขาย', 60);
        press(confirm, 'ยืนยันการขายวัสดุทั้งหมดไม่ได้');

        await runWait(() => getWeight() < before, 7000, 'ยังยืนยันไม่ได้ว่าน้ำหนักลดหลังขาย', 150);

        for (const key of SHOP_KEYS) { if (gameWin(key)) closeGameWindow(key); }
        await runWait(() => !SHOP_KEYS.some(gameWin), 4000, 'ปิดหน้าร้านไม่สำเร็จ', 250);
        log('ขายวัสดุทั้งหมดเสร็จ น้ำหนัก ' + Math.round(getWeight()) + '%');

        if (getWeight() >= CONFIG.sellAtWeightPct) {
            throw new Error('ขายแล้วแต่น้ำหนักยังถึง ' + CONFIG.sellAtWeightPct + '% กรุณาฝากของในคลัง');
        }
    }

    // ---- ซ่อมอุปกรณ์ที่ช่างตีเหล็กในค่าย ----
    // อ่านความทนทานอาวุธจากข้อความเตือนของเกม (รองรับทั้งไทยและอังกฤษ) · null = เกมไม่ได้แสดงเตือนอยู่
    //   ไทย: "อาวุธ ทน 19%"   อังกฤษ: "Weapon durability 19%"
    // เดินดูเฉพาะ text node (ไม่บังคับ layout) แล้วเช็กว่าองค์ประกอบนั้นมองเห็นอยู่
    const DURABILITY_TEXT = /(?:Weapon durability|อาวุธ\s*ทน(?:ทาน)?)\s*[:：]?\s*(\d{1,3})\s*%/i;
    function readWeaponDurabilityWarning() {
        const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
        for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            const text = node.nodeValue;
            if (!text || text.length > 200 || !/ทน|durab/i.test(text)) continue;
            const el = node.parentElement;
            if (!el || !el.getClientRects().length) continue;
            const m = DURABILITY_TEXT.exec(text) || DURABILITY_TEXT.exec((el.textContent || '').slice(0, 120));
            if (m) {
                const value = Number(m[1]);
                if (value >= 0 && value <= 100) return value;
            }
        }
        return null;
    }

    // ความทนทานของอุปกรณ์แต่ละชิ้น (เปอร์เซ็นต์) จากข้อมูลตัวละครของเกมโดยตรง
    //   NC.OnlineWorld.snap.self.dur = { weapon: 17, top: 98, pants: 98 }  (มีเฉพาะชิ้นที่มีความทนทาน)
    // ถ้าเกมยังไม่ส่งข้อมูลนี้ ใช้กล่องเตือนอาวุธบนจอแทน (ได้เฉพาะอาวุธ และเฉพาะตอนที่เกมเตือน)
    const DUR_SLOT_NAMES = {
        weapon: 'อาวุธ', top: 'เสื้อ', pants: 'กางเกง', shield: 'โล่', robe: 'เสื้อคลุม',
        cape: 'ผ้าคลุม', hat: 'หมวก', glasses: 'แว่น', acc1: 'เครื่องประดับ 1', acc2: 'เครื่องประดับ 2'
    };
    const DUR_SLOT_ORDER = ['weapon', 'top', 'pants'];

    function readGearDurability() {
        const gear = {};
        const raw = window.NC?.OnlineWorld?.snap?.self?.dur;
        if (raw && typeof raw === 'object') {
            for (const [slot, value] of Object.entries(raw)) {
                if (typeof value === 'number' && Number.isFinite(value) && value >= 0 && value <= 100) gear[slot] = value;
            }
        }
        if (!Object.keys(gear).length) {
            const warned = readWeaponDurabilityWarning();
            if (warned !== null) gear.weapon = warned;
        }
        return gear;
    }

    function gearDurabilityMin(gear = readGearDurability()) {
        const values = Object.values(gear);
        return values.length ? Math.min(...values) : null;
    }

    function formatGearDurability(gear) {
        const slots = Object.keys(gear).sort((a, b) => {
            const ia = DUR_SLOT_ORDER.indexOf(a), ib = DUR_SLOT_ORDER.indexOf(b);
            return (ia < 0 ? 99 : ia) - (ib < 0 ? 99 : ib) || a.localeCompare(b);
        });
        return slots.map(slot => `${DUR_SLOT_NAMES[slot] || slot} ${Math.round(gear[slot])}%`).join(' · ');
    }

    // อุปกรณ์ชิ้นใดชิ้นหนึ่งเหลือความทนทานถึงเกณฑ์ที่ตั้ง -> ต้องซ่อม
    function gearDurabilityLow() {
        const lowest = gearDurabilityMin();
        return lowest !== null && lowest <= CONFIG.repairAtDurabilityPct;
    }

    // ---- ซ่อนหน้าต่างเกมที่สคริปต์เปิดเอง (ร้านค้า/ซ่อมของ) ไม่ให้เห็นบนจอ ----
    // ใช้ MutationObserver ซ่อนตั้งแต่ที่หน้าต่างโผล่ใน DOM (ก่อนเบราว์เซอร์วาดเฟรมแรก) จึงไม่กะพริบ
    // ซ่อนด้วย opacity:0 + pointer-events:none เท่านั้น ปุ่มข้างในยังถูกสคริปต์กดได้ตามปกติ
    function startHidingWindows(keys) {
        const selector = keys.map(k => `#sq [data-sq="${k}"]`).join(',');
        const apply = () => {
            for (const w of document.querySelectorAll(selector)) {
                if (w.dataset.afHidden === '1') continue;
                w.dataset.afHidden = '1';
                w.style.setProperty('opacity', '0', 'important');
                w.style.setProperty('pointer-events', 'none', 'important');
            }
        };
        const observer = new MutationObserver(apply);
        observer.observe(document.querySelector('#sq') || document.body, {
            childList: true, subtree: true, attributes: true, attributeFilter: ['style', 'class', 'hidden']
        });
        apply();
        return () => {
            observer.disconnect();
            for (const w of document.querySelectorAll('[data-af-hidden="1"]')) {
                w.style.removeProperty('opacity');
                w.style.removeProperty('pointer-events');
                delete w.dataset.afHidden;
            }
        };
    }

    async function withHiddenWindows(keys, action) {
        const stop = CONFIG.hideTripWindows ? startHidingWindows(keys) : null;
        try { return await action(); }
        finally { if (stop) stop(); }
    }

    // ยิงคำสั่ง {"action":"repair"} ตรงเข้า OnlineWorld โดยไม่ต้องเปิดหน้าต่างงานฝีมือ
    async function sendDirectRepair() {
        const world = window.NC?.OnlineWorld;
        if (!world || typeof world.send !== 'function') return false;
        const cmd = { action: 'repair' };
        let refused = false;
        const canWatch = typeof world.refusalOf === 'function' && Array.isArray(world.eventHooks);
        const onResult = event => {
            try {
                if (world.refusalOf(cmd, event)) refused = true;
            } catch (_) { }
        };
        if (canWatch) world.eventHooks.push(onResult);
        try {
            world.send(cmd);
            await pause(800);
            return !refused;
        } finally {
            if (canWatch) {
                const i = world.eventHooks.indexOf(onResult);
                if (i >= 0) world.eventHooks.splice(i, 1);
            }
        }
    }

    const repairTrip = () => withHiddenWindows(['craft'], repairTripCore);

    async function repairTripCore() {
        await ensureAutoOff();
        if (!inCamp()) {
            updateStatus('กำลังกลับค่ายเพื่อซ่อม');
            await goToMap(CAMP_TARGET, { requireFullHp: false });
        }

        updateStatus('กำลังซ่อมอุปกรณ์');
        const sent = await sendDirectRepair();
        if (sent) {
            try {
                // รอให้ข้อมูลความทนทานของเกมอัปเดต (ถ้าเกมไม่ส่งข้อมูลนี้ gearDurabilityLow() จะเป็น false ทันที)
                await runWait(() => !gearDurabilityLow(), 3000, 'ความทนทานยังไม่เพิ่ม', 200);
                log('ซ่อมอุปกรณ์ทั้งหมดสำเร็จ ({"action":"repair"}) · ความทนทานต่ำสุด ' + (gearDurabilityMin() ?? '-') + '%');
                return;
            } catch (e) {
                if (e instanceof StopFarm) throw e;
                log('ส่งคำสั่งซ่อมตรงแล้วความทนทานยังไม่เพิ่ม · ใช้วิธีเดินไปหาช่างแทน');
            }
        }

        // Fallback: เปิดหน้าต่างงานฝีมือแบบซ่อน (opacity: 0) แล้วกดปุ่มเดินหาป๋าหมูหริ่ง (data-durwalk="1") + ซ่อมทั้งหมด (data-durfix="1")
        const craft = () => gameWin('craft');
        const ctl = sel => { const w = craft(); return w && vis(sel, w); };
        const repairAll = () => ctl('button[data-durfix="1"]');
        const walkSmith = () => ctl('button[data-durwalk="1"]');
        const nothing = b => /^(?:Nothing to repair|ไม่มีของต้องซ่อม|ซ่อมครบแล้ว)$/i.test((b?.innerText || '').trim());

        const hideCraft = () => {
            const w = craft();
            if (w) {
                w.style.opacity = '0';
                w.style.pointerEvents = 'none';
            }
        };

        await openGameWindow('Y', 'craft');
        hideCraft();

        if (!repairAll() && !walkSmith()) {
            const tab = await runWait(() => ctl('button[data-cgo="repair"]'), 2500, 'ไม่พบแท็บซ่อมของ');
            press(tab, 'เปิดแท็บซ่อมของไม่ได้');
            hideCraft();
        }

        let button = await runWait(() => { hideCraft(); return repairAll(); }, 2500, 'เกมยังไม่แสดงรายการซ่อม', 100);
        const walk = walkSmith();
        if (walk && !nothing(button)) {
            updateStatus('กำลังเดินไปหาป๋าหมูหริ่ง...');
            log('กดปุ่ม: ' + (walk.innerText || '').trim());
            press(walk, 'เดินไปหาป๋าหมูหริ่งไม่ได้');
            button = await runWait(() => {
                hideCraft();
                return !walkSmith() && repairAll();
            }, 30000, 'ยังเดินไปไม่ถึงป๋าหมูหริ่ง', 300);
        }

        hideCraft();
        if (!nothing(button)) {
            const txt = (button.innerText || '').replace(/\s+/g, ' ').trim();
            const quote = txt.match(/^(?:Repair all|ซ่อมทั้งหมด)\s*·\s*(\d+)\s+(?:items?|ชิ้น)\s*·\s*([\d,]+)\s+(?:coins?|เหรียญ)$/i);
            if (!quote || !Number(quote[1])) throw new Error('อ่านจำนวนอุปกรณ์หรือราคาซ่อมไม่ได้: ' + txt);
            log('ซ่อม ' + quote[1] + ' ชิ้น · ' + quote[2] + ' เหรียญ');
            press(button, 'กดซ่อมทั้งหมดไม่ได้');
            await runWait(() => {
                hideCraft();
                const cur = repairAll();
                return !cur || cur.disabled || nothing(cur);
            }, 7000, 'ยังยืนยันว่าซ่อมครบไม่ได้', 150);
        }

        closeGameWindow('craft');
        await runWait(() => !craft(), 3000, 'ปิดหน้าซ่อมของไม่สำเร็จ', 250);
    }

    // ---- ฟื้นตัวละคร (Return to Camp) ----
    async function revive() {
        updateStatus('ตัวละครล้ม · กำลังกลับค่าย');
        const readyAgain = () => !isDead() && !!hudAuto() && gameMapId() !== null;
        const deadline = performance.now() + 60000;
        let nextClick = 0;
        while (performance.now() < deadline) {
            if (!STATE.running) throw new StopFarm('stopped');
            const btn = gameButtonBy(/^(?:Return to Camp|กลับค่าย|กลับไปที่ค่าย)(?=$|[\s(\d])/i);
            if (!btn) { if (readyAgain()) return; }
            else if (!btn.disabled && performance.now() >= nextClick) { btn.click(); nextClick = performance.now() + 5000; }
            await sleep(300);
        }
        throw new Error('ยังฟื้นตัวละครไม่สำเร็จ');
    }

    // ---- ลูปหลัก ----
    async function farmLoop(token, target) {
        let failures = 0;
        while (STATE.running && STATE.runToken === token) {
            try {
                checkRun();
                if (!hudAuto() || gameMapId() === null) { updateStatus('รอเข้าเกม...'); await pause(1000); continue; }

                const weightHit = getWeight() >= CONFIG.sellAtWeightPct || !!weightPrompt();
                if (weightHit) { await sellTrip(); failures = 0; continue; }
                if (isHpLow()) { await lowHpTrip(target); failures = 0; continue; }
                if (gearDurabilityLow()) { await repairTrip(); failures = 0; continue; }

                if (gameMapId() !== target.mapId) { await goToMap(target); failures = 0; continue; }
                if (!isAutoOn()) { await startFarming(); failures = 0; continue; }

                updateStatus('กำลังฟาร์มที่ ' + target.name);
                await pause(CONFIG.checkIntervalMs > 2000 ? 2000 : CONFIG.checkIntervalMs);
            } catch (err) {
                if (err instanceof StopFarm || STATE.runToken !== token) break;
                if (err instanceof CharacterDown) {
                    try { await revive(); } catch (e) { if (e instanceof StopFarm) break; log('revive: ' + e.message); }
                    continue;
                }
                failures++;
                STATE.retryCount = failures;
                STATE.lastError = err.message;
                log(`ผิดพลาด (${failures}/${STATE.maxRetries}): ${err.message}`);
                try { if (mapWindow()) closeWorldMap(); } catch (_) { }
                if (failures >= STATE.maxRetries) {
                    updateStatus('หยุด: ' + err.message);
                    STATE.running = false;
                    break;
                }
                updateStatus('ลองใหม่: ' + err.message);
                try { await pause(CONFIG.retryDelayMs > 5000 ? 5000 : CONFIG.retryDelayMs); } catch (_) { break; }
            }
        }
        if (STATE.runToken === token) { STATE.running = false; updateStatus('หยุดทำงาน'); }
    }

    // ---- ส่งน้ำหนัก/ความทนทานไปแสดงบนแถบเหนือหน้าต่างเกม ----
    function readStats() {
        const wt = vis('#sq [data-f="wt"]')?.textContent.replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        const gear = readGearDurability();
        const gearMin = gearDurabilityMin(gear);
        const hp = vis('#sq [data-f="hpt"]')?.textContent.replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        return {
            hpNow: hp ? Number(hp[1]) : null,
            hpMax: hp ? Number(hp[2]) : null,
            hpPct: hp && Number(hp[2]) > 0 ? Math.round(Number(hp[1]) / Number(hp[2]) * 100) : null,
            sitting: isSittingState(),
            weightNow: wt ? Number(wt[1]) : null,
            weightMax: wt ? Number(wt[2]) : null,
            weightPct: wt && Number(wt[2]) > 0 ? Math.round(Number(wt[1]) / Number(wt[2]) * 100) : null,
            weaponDurability: gear.weapon ?? null,
            durMin: gearMin === null ? null : Math.round(gearMin),
            durLabel: formatGearDurability(gear)
        };
    }
    if (!window.__autoFarmStatsTimer) {
        window.__autoFarmStatsTimer = setInterval(() => {
            try { installLootHook(); } catch (_) { }
            try { notify('AUTO_FARM_STATS', { stats: readStats() }); } catch (_) { }
        }, 2000);
    }

    // =========================================================
    // Loot log: บันทึกการ์ด/รูนที่ได้ระหว่างฟาร์ม
    // ดักจาก NC.GainFeed.row เหมือน farm-loot-page.js ของตัวดั้งเดิม · บันทึกเฉพาะตอน AUTO เปิดอยู่
    //   key "g:m:bl_card_*" / "g:m:bl_rune_*"  และ  "g:r:<id>:<n>" (รูน)
    // =========================================================
    const LOOT_KEY = 'autofarm.loot.v1';
    const LOOT_LIMIT = 500;

    function validLoot(e) {
        return e && typeof e.id === 'string' && typeof e.name === 'string' &&
            Number.isSafeInteger(e.quantity) && e.quantity > 0 && Number.isFinite(e.at);
    }

    let lootLog = (() => {
        try {
            const saved = JSON.parse(localStorage.getItem(LOOT_KEY));
            return Array.isArray(saved) ? saved.filter(validLoot).slice(0, LOOT_LIMIT) : [];
        } catch (_) { return []; }
    })();

    function recordLoot(key, name, quantity) {
        if (typeof key !== 'string' || typeof name !== 'string' || !Number.isSafeInteger(quantity) || quantity <= 0) return;
        const material = /^g:m:(bl_(?:rune|card)_[a-z0-9_]+)$/i.exec(key);
        const rune = /^g:r:([a-z0-9_]+):(\d+)$/i.exec(key);
        const id = material?.[1] || (rune && `bl_rune_${rune[1]}_${rune[2]}`);
        if (!id || !isAutoOn()) return;

        lootLog.unshift({
            id,
            name: name.trim().slice(0, 120),
            kind: id.startsWith('bl_rune_') ? 'rune' : 'card',
            quantity,
            map: (vis('#sq [data-f="zone"]')?.textContent.trim() || STATE.mapName || '').slice(0, 120),
            at: Date.now()
        });
        if (lootLog.length > LOOT_LIMIT) lootLog.length = LOOT_LIMIT;
        try { localStorage.setItem(LOOT_KEY, JSON.stringify(lootLog)); } catch (_) { }
    }

    // ครอบ NC.GainFeed.row ครั้งเดียว (เรียกซ้ำได้ ไม่ซ้อนทับ) · เกมทำงานเหมือนเดิมเสมอ แม้ส่วนบันทึกจะพัง
    function installLootHook() {
        const feed = window.NC?.GainFeed;
        const original = feed?.row;
        if (typeof original !== 'function') return false;
        if (original.__autoFarmLoot) return true;
        const wrapped = function (key, picture, name, quantity, ...rest) {
            const result = original.call(this, key, picture, name, quantity, ...rest);
            try { recordLoot(key, name, quantity); } catch (_) { }
            return result;
        };
        wrapped.__autoFarmLoot = true;
        feed.row = wrapped;
        return true;
    }

    function clearLoot() {
        lootLog.length = 0;
        try { localStorage.removeItem(LOOT_KEY); } catch (_) { }
        return true;
    }

    // =========================================================
    // Public API
    // =========================================================
    window.AutoFarm = {
        scanMaps: function (options) {
            return scanMaps(options);
        },
        // อัปเดตสถานะวาร์ป/ทางลัดจากสถานะเกมทันที (ไม่ต้องสแกนเต็ม)
        refreshMaps: function (maps) {
            return refreshMaps(maps);
        },
        // การ์ด/รูนที่เก็บได้ระหว่างฟาร์ม (ใหม่สุดก่อน)
        getLoot: function () {
            installLootHook();
            return lootLog.slice();
        },
        clearLoot: function () {
            return clearLoot();
        },
        start: function (target) {
            if (STATE.running) return false;
            if (typeof target === 'string') target = (STATE.lastMaps || []).find(m => m.name === target) || null;
            if (!target || !target.mapId) {
                log('start: ไม่มีข้อมูลแมพ (ต้องสแกนแมพก่อน)');
                updateStatus('เริ่มไม่ได้: ไม่มีข้อมูลแมพ');
                return false;
            }
            STATE.mapName = target.name;
            STATE.running = true;
            STATE.retryCount = 0;
            STATE.lastError = '';
            STATE.runToken = ++farmToken;
            updateStatus('เริ่มทำงาน...');
            farmLoop(STATE.runToken, target);
            return true;
        },
        stop: function () {
            STATE.running = false;
            STATE.runToken = ++farmToken;
            updateStatus('หยุดทำงาน');
            log('หยุด AutoFarm');
        },
        status: function () {
            return {
                running: STATE.running,
                mapName: STATE.mapName,
                currentAction: STATE.currentAction,
                weight: getWeight(),
                durability: getDurability(),
                isDead: isDead(),
                isAutoOn: isAutoOn(),
                retryCount: STATE.retryCount
            };
        },
        setConfig: function (opts) {
            Object.assign(CONFIG, opts || {});
            log('Config อัปเดต: ' + JSON.stringify(CONFIG));
        }
    };

    try { installLootHook(); } catch (_) { }
    log('AutoFarm v1.18 พร้อมใช้งาน');
})();