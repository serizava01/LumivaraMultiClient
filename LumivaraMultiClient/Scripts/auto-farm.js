/**
 * Auto Farm Helper v1.2
 * - เปิดแผนที่โลกจริง (button.mbtn[data-panel="bigmap"]) + ค้นหาข้าม document & iframe
 * - ดึงรายชื่อแมพจาก Wiki (/wiki/index.html) มาเทียบกับแมพในเกม
 * - อ่านช่วง Lv, EXP %, และสถานะเหมาะกับเลเวล
 * - ไม่มีการตรวจจับ/ใช้ยาเลือดหรือมานาก่อนเริ่มฟาร์ม
 */
(function () {
    'use strict';

    window.__autoFarmInstalled = true;

    const STATE = {
        running: false,
        mapName: '',
        currentAction: '',
        lastError: '',
        retryCount: 0,
        maxRetries: 3,
        lastWeight: 0,
        lastDurability: 100,
        loopId: 0
    };

    const CONFIG = {
        sellAtWeightPct: 70,
        repairAtDurabilityPct: 20,
        requirePotions: false,
        skipHpManaCheck: true,
        wikiUrl: '/wiki/index.html',
        retryDelayMs: 10000,
        checkIntervalMs: 5000,
        actionTimeoutMs: 30000
    };

    // =========================================================
    // DOM & Frame Helpers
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

    function findButton(pattern, scopeDocs) {
        const buttons = scopeDocs
            ? scopeDocs.flatMap(d => [...d.querySelectorAll('button, [role="button"]')])
            : queryAllAcrossDocs('button, [role="button"]');
        return buttons.find(b => !b.disabled && isVisible(b) && pattern.test((b.innerText || b.textContent || '').trim()));
    }

    function findButtonContains(text, scopeDocs) {
        const buttons = scopeDocs
            ? scopeDocs.flatMap(d => [...d.querySelectorAll('button, [role="button"]')])
            : queryAllAcrossDocs('button, [role="button"]');
        return buttons.find(b => !b.disabled && isVisible(b) && (b.innerText || b.textContent || '').includes(text));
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
        const lvEl = queryFirstAcrossDocs('.clv, .cport, .cframe');
        if (!lvEl) return null;
        const m = (lvEl.textContent || '').match(/\bLv\.?\s*(\d+)\b/i);
        return m ? Number(m[1]) : null;
    }

    function getWeight() {
        const el = queryFirstAcrossDocs('#sq [data-f="wt"], [data-f="wt"]');
        if (!el) return 0;
        const match = (el.textContent || '').replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        return match && Number(match[2]) > 0 ? (Number(match[1]) / Number(match[2])) * 100 : 0;
    }

    function getDurability() {
        for (const doc of getAllDocs()) {
            const text = doc.body?.innerText || '';
            const match = text.match(/(?:Weapon durability|ความทนทาน(?:อาวุธ)?)\s*:?\s*(\d{1,3})\s*%/i);
            if (match) return Number(match[1]);
        }
        return 100;
    }

    function isDead() {
        return !!(findButtonContains('Return to Camp') || findButtonContains('กลับค่าย'));
    }

    function isAutoOn() {
        const el = queryFirstAcrossDocs('#sq button[data-a="autoT"] [data-f="afon"], [data-f="afon"]');
        return !!(el && !el.hidden && isVisible(el));
    }

    function getCurrentMap() {
        const hereRow = queryFirstAcrossDocs('.ol-map-row.here');
        if (hereRow) {
            return (hereRow.textContent || '')
                .replace(/·\s*คุณอยู่ที่นี่.*$/i, '')
                .replace(/\d+\s*คน$/i, '')
                .trim();
        }
        const el = queryFirstAcrossDocs('#sq [data-f="zone"], [data-f="zone"]');
        return el ? (el.textContent || '').trim() : '';
    }

    // =========================================================
    // Wiki Map Reference (ดึงรายชื่อแมพจาก Wiki)
    // =========================================================
    async function fetchWikiMaps() {
        try {
            const res = await fetch(CONFIG.wikiUrl, { credentials: 'same-origin' });
            if (!res.ok) {
                log(`Wiki HTTP ${res.status}, ข้ามการดึงข้อมูล Wiki`);
                return [];
            }

            const html = await res.text();
            const doc = new DOMParser().parseFromString(html, 'text/html');
            const mapByKey = new Map();

            // 1) ตรวจหาจากตารางหรือบล็อกใน Wiki
            const candidates = [...doc.querySelectorAll('tr, li, a, td, h2, h3, h4, .map-card, .zone-item, div')];
            for (const el of candidates) {
                if (el.children && el.children.length > 6) continue;

                const rawText = (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (!rawText || rawText.length < 2 || rawText.length > 140) continue;

                const lvRangeMatch = rawText.match(/\bLv\.?\s*(\d+)\s*[-–~]\s*(\d+)\b/i);
                const lvSingleMatch = rawText.match(/\bLv\.?\s*(\d+)\b/i);
                const href = el.getAttribute?.('href') || '';

                const looksLikeMap =
                    !!lvRangeMatch ||
                    /map|zone|area|field|patch|camp|forest|cave|dungeon|shaft|peak|วิหาร|หอ|ป่า|ทุ่ง|ถ้ำ|เหมือง|ค่าย|ไร่|เกาะ|สุสาน|ทะเลสาบ|สวน/i.test(rawText + ' ' + href);

                if (!looksLikeMap) continue;

                let cleanName = rawText
                    .replace(/\bLv\.?\s*\d+(?:\s*[-–~]\s*\d+)?\b.*$/i, '')
                    .replace(/\s*[-–|•:]\s*$/, '')
                    .trim();

                // หากข้อความมีหลายคอลัมน์คั่นด้วยช่องว่าง/ขีด เอาเฉพาะชื่อด้านหน้า
                if (cleanName.includes(' · ')) {
                    cleanName = cleanName.split(' · ')[0].trim();
                }

                const key = normalizeMapName(cleanName);
                if (!key || key.length < 2 || /^(lv|exp|hp|sp|map|zone|wiki|home|news)$/i.test(key)) continue;

                const minLv = lvRangeMatch ? Number(lvRangeMatch[1]) : (lvSingleMatch ? Number(lvSingleMatch[1]) : null);
                const maxLv = lvRangeMatch ? Number(lvRangeMatch[2]) : minLv;

                if (!mapByKey.has(key)) {
                    mapByKey.set(key, {
                        wikiName: cleanName,
                        minLevel: minLv,
                        maxLevel: maxLv,
                        levelText: minLv !== null ? (maxLv && maxLv !== minLv ? `${minLv}-${maxLv}` : `${minLv}`) : null
                    });
                } else {
                    const existing = mapByKey.get(key);
                    if (existing.minLevel === null && minLv !== null) {
                        existing.minLevel = minLv;
                        existing.maxLevel = maxLv;
                        existing.levelText = maxLv && maxLv !== minLv ? `${minLv}-${maxLv}` : `${minLv}`;
                    }
                }
            }

            return [...mapByKey.values()];
        } catch (err) {
            log(`Fetch wiki warning: ${err.message}`);
            return [];
        }
    }

    // =========================================================
    // Map Scanner (เปิด bigmap -> สแกนทีละแมพ -> เทียบ Wiki)
    // =========================================================
    async function openBigMap() {
        // ปุ่มเปิดแผนที่โลกจริงจาก DOM: button.mbtn[data-panel="bigmap"]
        const mapBtn =
            queryFirstAcrossDocs('button.mbtn[data-panel="bigmap"]') ||
            queryFirstAcrossDocs('[data-panel="bigmap"]') ||
            queryFirstAcrossDocs('#sq button[data-a="M"]') ||
            findButton(/^M$/i);

        if (!mapBtn) {
            throw new Error('ไม่พบปุ่มเปิดแผนที่โลก (button.mbtn[data-panel="bigmap"])');
        }

        mapBtn.click();
        await sleep(1200);
    }

    function closeBigMap() {
        const closeBtns = queryAllAcrossDocs('[data-sqb="close"], .modal-close, .close-btn, button.close');
        for (const btn of closeBtns) {
            if (isVisible(btn)) {
                try { btn.click(); } catch (e) { }
            }
        }
    }

    function parseMapMetadata(text, regionName, playerLv) {
        const clean = (text || '').replace(/\s+/g, ' ').trim();
        const lvRange = clean.match(/\bLv\.?\s*(\d+)\s*[-–~]\s*(\d+)\b/i);
        const lvSingle = clean.match(/\bLv\.?\s*(\d+)\b/i);
        const expMatch = clean.match(/\bEXP\s*(\d{1,3})\s*%/i);

        const minLevel = lvRange ? Number(lvRange[1]) : (lvSingle ? Number(lvSingle[1]) : null);
        const maxLevel = lvRange ? Number(lvRange[2]) : minLevel;
        const levelText = minLevel !== null ? (maxLevel && maxLevel !== minLevel ? `${minLevel}-${maxLevel}` : `${minLevel}`) : null;
        const expPct = expMatch ? Number(expMatch[1]) : null;

        let fit = null;
        if (/เหมาะกับเลเวล|Level fits/i.test(clean)) fit = 'fit';
        else if (/ยากเกิน|เลเวลสูงเกิน|outclass/i.test(clean)) fit = 'hard';
        else if (/ง่ายเกิน|Too easy/i.test(clean)) fit = 'easy';
        else if (playerLv !== null && minLevel !== null) {
            const targetMax = maxLevel ?? minLevel;
            if (playerLv >= minLevel - 5 && playerLv <= targetMax + 8) fit = 'fit';
            else if (playerLv < minLevel - 5) fit = 'hard';
            else fit = 'easy';
        }

        // ตัดส่วน Lv / EXP / สถานะออกเพื่อให้เหลือชื่อแมพ
        const namePart = clean
            .replace(/\bLv\.?\s*\d+(?:\s*[-–~]\s*\d+)?\b.*$/i, '')
            .replace(/·\s*คุณอยู่ที่นี่.*$/i, '')
            .replace(/\d+\s*คน$/i, '')
            .trim();

        return {
            name: namePart || clean,
            region: regionName || 'World Map',
            level: minLevel,
            maxLevel,
            levelText,
            expPct,
            fit
        };
    }

    async function scanMaps() {
        log('เริ่มเปิดแผนที่โลกและสแกนแมพ...');
        updateStatus('กำลังโหลด Wiki และเปิดแผนที่...');

        const playerLv = getPlayerLevel();
        const wikiMaps = await fetchWikiMaps();
        const wikiByKey = new Map(wikiMaps.map(w => [normalizeMapName(w.wikiName), w]));

        await openBigMap();

        const scannedByKey = new Map();

        // 1) ค้นหา Tab โซน / Region ภายในแผงแผนที่ (รองรับทั้งโครงสร้างเก่าและใหม่)
        const regionTabs = queryAllAcrossDocs('button.tab[data-r], [role="tab"][data-r], .map-tab, .region-tab')
            .filter(el => isVisible(el));

        if (regionTabs.length > 0) {
            for (const tab of regionTabs) {
                const regionName = (tab.innerText || tab.textContent || '').trim() || 'Region';
                updateStatus(`สแกนโซน ${regionName}...`);
                if (!tab.classList.contains('on') && !tab.classList.contains('active')) {
                    tab.click();
                    await sleep(800);
                }

                const pins = queryAllAcrossDocs('button.mw-pin[data-map], .mw-pin[data-map], .map-pin, [data-map-id]')
                    .filter(el => isVisible(el));

                for (const pin of pins) {
                    const rawLabel =
                        pin.querySelector('.mw-tag b')?.textContent ||
                        pin.getAttribute('aria-label') ||
                        pin.title ||
                        pin.innerText ||
                        pin.textContent || '';

                    if (!rawLabel.trim()) continue;

                    pin.click();
                    await sleep(400);

                    const infoBox = queryFirstAcrossDocs('[data-f="info"], .map-info, .bigmap-info, .pin-info');
                    const combinedText = `${rawLabel.trim()} ${infoBox ? infoBox.innerText : ''}`;
                    const meta = parseMapMetadata(combinedText, regionName, playerLv);
                    const locked = /locked|ล็อก|ยังไม่ปลด|req/i.test(combinedText) || !!pin.disabled;
                    const canFarm = !locked && meta.fit !== 'hard';

                    const key = normalizeMapName(meta.name);
                    if (key) {
                        scannedByKey.set(key, {
                            ...meta,
                            mapId: pin.dataset.map || pin.dataset.mapId || null,
                            locked,
                            canFarm
                        });
                    }
                }
            }
        }

        // 2) อ่านรายการแมพจาก DOM ที่เปิดอยู่ในหน้าแผนที่หรือรายการแมพ (.ol-map-row / ลิสต์ใน bigmap)
        const visibleMapElements = queryAllAcrossDocs('.ol-map-row, [data-panel="bigmap"] li, [data-panel="bigmap"] button, [data-sq="map"] button, .bigmap-list > div, .map-list > div')
            .filter(el => isVisible(el));

        for (const el of visibleMapElements) {
            const txt = (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim();
            if (!txt || txt.length < 2 || txt.length > 120) continue;
            if (/^(M|ปิด|Close|ยกเลิก|Cancel)$/i.test(txt)) continue;

            const meta = parseMapMetadata(txt, 'World Map', playerLv);
            const key = normalizeMapName(meta.name);
            if (!key || key.length < 2) continue;

            if (!scannedByKey.has(key)) {
                const locked = /locked|ล็อก|ยังไม่ปลด/i.test(txt) || !!el.disabled;
                scannedByKey.set(key, {
                    ...meta,
                    mapId: el.dataset?.map || el.dataset?.mapId || null,
                    locked,
                    canFarm: !locked && meta.fit !== 'hard'
                });
            }
        }

        closeBigMap();

        // 3) เทียบกับรายการแมพจาก Wiki (ถ้าในเกมเจอแมพ ให้เติมข้อมูล Wiki; ถ้า Wiki มีแมพเพิ่มที่ยังไม่ติดใน DOM ก็ระบุไว้ด้วย)
        const finalMaps = [];
        const matchedWikiKeys = new Set();

        for (const [key, gameMap] of scannedByKey.entries()) {
            let wikiMatch = wikiByKey.get(key) || null;
            if (!wikiMatch) {
                for (const [wk, wv] of wikiByKey.entries()) {
                    if (wk.includes(key) || key.includes(wk)) {
                        wikiMatch = wv;
                        matchedWikiKeys.add(wk);
                        break;
                    }
                }
            } else {
                matchedWikiKeys.add(key);
            }

            const level = gameMap.level ?? wikiMatch?.minLevel ?? null;
            const maxLevel = gameMap.maxLevel ?? wikiMatch?.maxLevel ?? level;
            const levelText = gameMap.levelText ?? wikiMatch?.levelText ?? null;

            let fit = gameMap.fit;
            if (!fit && playerLv !== null && level !== null) {
                const upper = maxLevel ?? level;
                if (playerLv >= level - 5 && playerLv <= upper + 8) fit = 'fit';
                else if (playerLv < level - 5) fit = 'hard';
                else fit = 'easy';
            }

            finalMaps.push({
                ...gameMap,
                level,
                maxLevel,
                levelText,
                fit,
                canFarm: !gameMap.locked && fit !== 'hard',
                inWiki: !!wikiMatch
            });
        }

        // เติมแมพจาก Wiki ที่ยังไม่พบใน DOM รอบแรก (เผื่อเป็นแมพที่ต้องค้นหา/วาร์ปไป)
        for (const [wk, wv] of wikiByKey.entries()) {
            if (matchedWikiKeys.has(wk)) continue;
            let fit = null;
            if (playerLv !== null && wv.minLevel !== null) {
                const upper = wv.maxLevel ?? wv.minLevel;
                if (playerLv >= wv.minLevel - 5 && playerLv <= upper + 8) fit = 'fit';
                else if (playerLv < wv.minLevel - 5) fit = 'hard';
                else fit = 'easy';
            }

            finalMaps.push({
                name: wv.wikiName,
                region: 'Wiki',
                level: wv.minLevel,
                maxLevel: wv.maxLevel,
                levelText: wv.levelText,
                expPct: null,
                fit,
                locked: false,
                canFarm: fit !== 'hard',
                inWiki: true
            });
        }

        log(`สแกนเสร็จ: รวม ${finalMaps.length} แมพ (ในเกม ${scannedByKey.size} แมพ, Wiki ${wikiMaps.length} แมพ)`);
        notify('AUTO_FARM_MAPS', { maps: finalMaps });
        updateStatus('สแกนเสร็จ');
        return finalMaps;
    }

    // =========================================================
    // Actions (ไม่ใช้ยาเลือด/มานา)
    // =========================================================
    async function revive() {
        updateStatus('ฟื้นตัว...');
        const btn = findButtonContains('Return to Camp') || findButtonContains('กลับค่าย');
        if (btn) {
            btn.click();
            await sleep(2000);
        }
    }

    async function warpToCamp() {
        updateStatus('วาร์ปกลับค่ายกลางป่า...');
        await openBigMap();

        const campPin = queryAllAcrossDocs('button.mw-pin, .mw-pin, .ol-map-row, button, [role="button"]').find(b => {
            const label = (b.getAttribute?.('aria-label') || b.title || b.textContent || '');
            return isVisible(b) && /Forest Camp|ค่ายกลางป่า/i.test(label);
        });

        if (campPin) {
            campPin.click();
            await sleep(800);
        }

        const warpBtn = queryFirstAcrossDocs('button[data-warp="camp"]') || findButton(/Warp|วาร์ป/i);
        if (warpBtn && !warpBtn.disabled) {
            warpBtn.click();
            await sleep(2500);
        } else {
            closeBigMap();
        }
    }

    async function sellMaterials() {
        updateStatus('ขายของ...');

        if (!/Camp|ค่าย/i.test(getCurrentMap())) {
            await warpToCamp();
        }

        if (isAutoOn()) {
            const autoBtn = queryFirstAcrossDocs('#sq button[data-a="autoT"], button[data-a="autoT"]');
            if (autoBtn) { autoBtn.click(); await sleep(800); }
        }

        const shopBtn = queryFirstAcrossDocs('#sq button[data-a="B"], button[data-a="B"]');
        if (shopBtn) { shopBtn.click(); await sleep(1500); }

        const walkBtn = findButtonContains('Walk to Uncle Coco') || findButtonContains('พาไป');
        if (walkBtn) {
            walkBtn.click();
            await sleep(5000);
        }

        const sellTab = queryFirstAcrossDocs('button[data-tab="sell"]');
        if (sellTab && !sellTab.classList.contains('on')) {
            sellTab.click();
            await sleep(600);
        }

        const sellAllBtn = findButton(/Sell All|ขายทั้งหมด/i);
        if (sellAllBtn) {
            sellAllBtn.click();
            await sleep(1000);

            const confirmBtn = findButton(/Press again|กดอีกครั้ง|กดซ้ำ/i);
            if (confirmBtn) {
                confirmBtn.click();
                await sleep(1500);
            }
        }

        closeBigMap();
        log('ขายของสำเร็จ');
    }

    async function repairEquipment() {
        updateStatus('ซ่อมของ...');

        if (!/Camp|ค่าย/i.test(getCurrentMap())) {
            await warpToCamp();
        }

        if (isAutoOn()) {
            const autoBtn = queryFirstAcrossDocs('#sq button[data-a="autoT"], button[data-a="autoT"]');
            if (autoBtn) { autoBtn.click(); await sleep(800); }
        }

        const craftBtn = queryFirstAcrossDocs('#sq button[data-a="Y"], button[data-a="Y"]');
        if (craftBtn) { craftBtn.click(); await sleep(1500); }

        const repairBtn = findButton(/Repair All|ซ่อมทั้งหมด/i);
        if (repairBtn) {
            repairBtn.click();
            await sleep(2000);
        }

        closeBigMap();
        log('ซ่อมของสำเร็จ');
    }

    async function startAuto() {
        updateStatus('เริ่ม AUTO...');

        const autoBtn = queryFirstAcrossDocs('#sq button[data-a="auto"], button[data-a="auto"]') || findButton(/^AUTO$/i);
        if (autoBtn) { autoBtn.click(); await sleep(1500); }

        const startBtn = findButton(/Start Farming|เริ่มฟาร์ม/i);
        if (startBtn) {
            startBtn.click();
            await sleep(2000);
        }

        log('AUTO เริ่มแล้ว');
    }

    // =========================================================
    // Main Loop (ไม่ตรวจเช็กยาเลือด/มานา)
    // =========================================================
    async function farmLoop(loopId) {
        while (STATE.running && STATE.loopId === loopId) {
            try {
                if (isDead()) {
                    await revive();
                    await sleep(3000);
                    STATE.retryCount = 0;
                    continue;
                }

                const weight = getWeight();
                STATE.lastWeight = weight;
                if (weight >= CONFIG.sellAtWeightPct) {
                    await sellMaterials();
                    STATE.retryCount = 0;
                    continue;
                }

                const durability = getDurability();
                STATE.lastDurability = durability;
                if (durability <= CONFIG.repairAtDurabilityPct) {
                    await repairEquipment();
                    STATE.retryCount = 0;
                    continue;
                }

                if (!isAutoOn()) {
                    updateStatus('AUTO หยุด · เริ่มใหม่...');
                    await startAuto();
                    STATE.retryCount = 0;
                    continue;
                }

                updateStatus(`ฟาร์ม (${weight.toFixed(0)}% | ${durability}%)`);
                await sleep(CONFIG.checkIntervalMs);

            } catch (err) {
                STATE.lastError = err.message;
                STATE.retryCount++;
                log(`Error: ${err.message} (${STATE.retryCount}/${STATE.maxRetries})`);

                if (STATE.retryCount >= CONFIG.maxRetries) {
                    log('Retry ครบ · หยุด');
                    STATE.running = false;
                    updateStatus('หยุดหลัง retry');
                } else {
                    updateStatus(`Error · retry ${STATE.retryCount}/${STATE.maxRetries} ใน 10 วิ`);
                    await sleep(CONFIG.retryDelayMs);
                }
            }
        }
    }

    // =========================================================
    // Public API
    // =========================================================
    window.AutoFarm = {
        scanMaps: async function () {
            try {
                return await scanMaps();
            } catch (err) {
                log(`Scan failed: ${err.message}`);
                return [];
            }
        },
        start: function (mapName) {
            if (STATE.running) {
                log('กำลังทำงานอยู่');
                return false;
            }
            STATE.mapName = mapName || 'ไร่ฟักทอง';
            STATE.running = true;
            STATE.retryCount = 0;
            STATE.loopId++;
            updateStatus('เริ่มทำงาน...');
            farmLoop(STATE.loopId);
            return true;
        },
        stop: function () {
            STATE.running = false;
            STATE.loopId++;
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

    log('AutoFarm v1.2 พร้อมใช้งาน (รองรับ bigmap + iframe + เทียบ Wiki, ไม่ใช้ยา)');
})();