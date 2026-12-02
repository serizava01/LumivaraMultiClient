/**
 * Auto Farm Helper v1.1
 * ฟีเจอร์: สแกนแมพ (เทียบ Wiki + สถานะในเกม), วาร์ป, ขายของ, ซ่อมของ, รีสตาร์ท AUTO
 * ไม่มีการตรวจจับยาเลือด/มานาก่อนเริ่มฟาร์ม
 */
(function () {
    'use strict';

    // รองรับการฉีดซ้ำเมื่อ reload หน้าเว็บใหม่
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
    // Helpers
    // =========================================================
    function isVisible(el) {
        if (!el) return false;
        const style = getComputedStyle(el);
        if (style.display === 'none' || style.visibility === 'hidden' || Number(style.opacity) === 0) {
            return false;
        }
        return el.getClientRects().length > 0 || el.offsetParent !== null;
    }

    function findButton(pattern, scope) {
        scope = scope || document;
        return [...scope.querySelectorAll('button')].find(b =>
            !b.disabled && isVisible(b) && pattern.test((b.innerText || '').trim())
        );
    }

    function findButtonContains(text, scope) {
        scope = scope || document;
        return [...scope.querySelectorAll('button')].find(b =>
            !b.disabled && isVisible(b) && (b.innerText || '').includes(text)
        );
    }

    function sleep(ms) {
        return new Promise(r => setTimeout(r, ms));
    }

    function normalizeMapName(name) {
        return (name || '')
            .toLowerCase()
            .replace(/\(.*?\)/g, '')
            .replace(/\blv\.?\s*\d+\b/gi, '')
            .replace(/[^a-z0-9ก-๙\s]/gi, ' ')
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
    function getWeight() {
        const el = document.querySelector('#sq [data-f="wt"]');
        if (!el) return 0;
        const match = (el.textContent || '').replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        return match && Number(match[2]) > 0 ? (Number(match[1]) / Number(match[2])) * 100 : 0;
    }

    function getDurability() {
        const match = (document.body.innerText || '').match(/Weapon durability\s+(\d{1,3})\s*%/i);
        return match ? Number(match[1]) : 100;
    }

    function isDead() {
        return !!findButtonContains('Return to Camp');
    }

    function isAutoOn() {
        const el = document.querySelector('#sq button[data-a="autoT"] [data-f="afon"]');
        return !!(el && !el.hidden && isVisible(el));
    }

    function getCurrentMap() {
        const el = document.querySelector('#sq [data-f="zone"]');
        return el ? (el.textContent || '').trim() : '';
    }

    // =========================================================
    // Wiki Map Reference (ดึงรายชื่อแมพจาก Wiki มาเทียบ)
    // =========================================================
    async function fetchWikiMaps() {
        try {
            const res = await fetch(CONFIG.wikiUrl, { credentials: 'same-origin' });
            if (!res.ok) {
                log(`Wiki HTTP ${res.status}, ข้ามการเทียบ Wiki`);
                return [];
            }

            const html = await res.text();
            const doc = new DOMParser().parseFromString(html, 'text/html');

            // ค้นหาองค์ประกอบที่อาจเป็นรายชื่อแมพใน Wiki
            const candidates = [...doc.querySelectorAll('a, td, li, tr, h2, h3, h4, span, div')];
            const mapByKey = new Map();

            for (const el of candidates) {
                // ข้าม container ขนาดใหญ่ที่มีลูกซ้อนเยอะเกินไป
                if (el.children && el.children.length > 4) continue;

                const rawText = (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (!rawText || rawText.length < 2 || rawText.length > 90) continue;

                const href = el.getAttribute?.('href') || '';
                const lvMatch = rawText.match(/\blv\.?\s*(\d+)\b/i);
                const looksLikeMapEntry =
                    /map|zone|area|field|patch|camp|forest|cave|dungeon|ruins|valley|hills|plains|shrine|tower/i.test(rawText) ||
                    /map|zone|area|field|dungeon/i.test(href) ||
                    !!lvMatch;

                if (!looksLikeMapEntry) continue;

                const cleanName = rawText
                    .replace(/\s*[-–|•:]\s*lv\.?\s*\d+.*$/i, '')
                    .replace(/\s*\(lv\.?\s*\d+.*?\)\s*$/i, '')
                    .trim();

                const key = normalizeMapName(cleanName);
                if (!key || key.length < 2) continue;

                const wikiLevel = lvMatch ? Number(lvMatch[1]) : null;
                if (!mapByKey.has(key)) {
                    mapByKey.set(key, {
                        wikiName: cleanName,
                        wikiLevel,
                        wikiHref: href || null
                    });
                } else if (wikiLevel !== null && mapByKey.get(key).wikiLevel === null) {
                    mapByKey.get(key).wikiLevel = wikiLevel;
                }
            }

            return [...mapByKey.values()];
        } catch (err) {
            log(`ไม่สามารถดึงข้อมูล Wiki ได้: ${err.message}`);
            return [];
        }
    }

    // =========================================================
    // Map Scanner (สแกน World Map + เทียบกับ Wiki)
    // =========================================================
    async function scanMaps() {
        log('เริ่มสแกนแมพและเทียบกับ Wiki...');
        updateStatus('สแกนแมพ...');

        const mapBtn = document.querySelector('#sq button[data-a="M"]');
        if (!mapBtn) {
            throw new Error('ไม่พบปุ่ม World Map');
        }
        mapBtn.click();
        await sleep(1500);

        const mapPanel = document.querySelector('#sq [data-sq="map"]');
        if (!mapPanel || !isVisible(mapPanel)) {
            throw new Error('World Map ไม่เปิด');
        }

        const regions = [...mapPanel.querySelectorAll('button.tab[data-r], [role="tab"][data-r]')]
            .filter(b => isVisible(b))
            .map(b => ({ id: b.dataset.r, name: (b.innerText || b.textContent || '').trim() }));

        if (!regions.length) {
            throw new Error('ไม่พบ Region Tabs');
        }

        const rawMaps = [];

        for (const region of regions) {
            updateStatus(`สแกน ${region.name}...`);
            try {
                const regionBtn = [...mapPanel.querySelectorAll('button.tab[data-r], [role="tab"][data-r]')]
                    .find(b => b.dataset.r === region.id && isVisible(b));
                if (regionBtn && !regionBtn.classList.contains('on')) {
                    regionBtn.click();
                    await sleep(900);
                }

                const pins = [...mapPanel.querySelectorAll('button.mw-pin[data-map], .mw-pin[data-map]')]
                    .filter(b => isVisible(b) && !b.disabled);

                for (const pin of pins) {
                    const label =
                        pin.querySelector('.mw-tag b')?.textContent ||
                        pin.getAttribute('aria-label') ||
                        pin.title ||
                        pin.textContent;

                    if (!label || !label.trim()) continue;

                    pin.click();
                    await sleep(450);

                    const info = mapPanel.querySelector('[data-f="info"]');
                    let level = null;
                    let fit = null;
                    let locked = false;

                    if (info) {
                        const infoText = info.textContent || '';
                        locked = /locked|req(?:uired)?|unlock/i.test(infoText);

                        const tags = [...info.querySelectorAll('.tag')].map(t => (t.textContent || '').trim());
                        const lvMatch = tags.find(t => /Lv\.?\s*\d+/i.test(t)) || infoText.match(/Lv\.?\s*\d+/i)?.[0];
                        if (lvMatch) {
                            const num = lvMatch.match(/\d+/)?.[0];
                            if (num) level = Number(num);
                        }

                        if (tags.some(t => /Level fits/i.test(t)) || /Level fits/i.test(infoText)) fit = 'fit';
                        else if (tags.some(t => /outclass/i.test(t)) || /outclass/i.test(infoText)) fit = 'hard';
                        else if (tags.some(t => /Too easy/i.test(t)) || /Too easy/i.test(infoText)) fit = 'easy';
                    }

                    const isPinEnabled = pin.tagName === 'BUTTON' ? !pin.disabled : !pin.classList.contains('disabled');
                    const canFarm = isPinEnabled && !locked && fit !== 'hard';

                    rawMaps.push({
                        name: label.trim(),
                        region: region.name,
                        regionId: region.id,
                        mapId: pin.dataset.map,
                        level,
                        fit,
                        locked,
                        canFarm
                    });
                }
            } catch (err) {
                log(`Error scanning ${region.name}: ${err.message}`);
            }
        }

        const closeBtn = mapPanel.querySelector('[data-sqb="close"]');
        if (closeBtn) closeBtn.click();

        // เทียบกับรายชื่อแมพจาก Wiki
        const wikiMaps = await fetchWikiMaps();
        const wikiByKey = new Map();
        for (const w of wikiMaps) {
            const k = normalizeMapName(w.wikiName);
            if (k && !wikiByKey.has(k)) wikiByKey.set(k, w);
        }

        const maps = rawMaps.map(m => {
            const normName = normalizeMapName(m.name);
            let wikiMatch = wikiByKey.get(normName) || null;

            // เผื่อชื่อใน Wiki มีคำนำหน้า/ต่อท้ายบางส่วนตรงกัน
            if (!wikiMatch && normName.length >= 3) {
                for (const [wk, wv] of wikiByKey.entries()) {
                    if (wk.includes(normName) || normName.includes(wk)) {
                        wikiMatch = wv;
                        break;
                    }
                }
            }

            return {
                ...m,
                inWiki: !!wikiMatch,
                wikiName: wikiMatch ? wikiMatch.wikiName : null,
                wikiLevel: wikiMatch ? wikiMatch.wikiLevel : null,
                level: m.level ?? (wikiMatch ? wikiMatch.wikiLevel : null)
            };
        });

        const farmableCount = maps.filter(x => x.canFarm).length;
        log(`สแกนเสร็จ: ${maps.length} แมพ (ไปฟาร์มได้ ${farmableCount} แมพ, พบใน Wiki ${maps.filter(x => x.inWiki).length} แมพ)`);
        notify('AUTO_FARM_MAPS', { maps });
        updateStatus('สแกนเสร็จ');
        return maps;
    }

    // =========================================================
    // Actions
    // =========================================================
    async function revive() {
        updateStatus('ฟื้นตัว...');
        const btn = findButtonContains('Return to Camp');
        if (btn) {
            btn.click();
            await sleep(2000);
        }
    }

    async function warpToCamp() {
        updateStatus('วาร์ปกลับ Forest Camp...');

        const mapBtn = document.querySelector('#sq button[data-a="M"]');
        if (mapBtn) {
            mapBtn.click();
            await sleep(1000);
        }

        const campPin = [...document.querySelectorAll('button.mw-pin, .mw-pin')].find(
            b => (b.getAttribute('aria-label') || b.title || b.textContent || '').includes('Forest Camp')
        );
        if (campPin) {
            campPin.click();
            await sleep(800);
        }

        const warpBtn = document.querySelector('button[data-warp="camp"]');
        if (warpBtn && !warpBtn.disabled) {
            warpBtn.click();
            await sleep(2500);
        } else {
            const closeBtn = document.querySelector('#sq [data-sq="map"] [data-sqb="close"]');
            if (closeBtn) closeBtn.click();
        }
    }

    async function sellMaterials() {
        updateStatus('ขายของ...');

        if (!getCurrentMap().includes('Camp')) {
            await warpToCamp();
        }

        if (isAutoOn()) {
            const autoBtn = document.querySelector('#sq button[data-a="autoT"]');
            if (autoBtn) { autoBtn.click(); await sleep(800); }
        }

        const shopBtn = document.querySelector('#sq button[data-a="B"]');
        if (shopBtn) { shopBtn.click(); await sleep(1500); }

        const walkBtn = findButtonContains('Walk to Uncle Coco') || findButtonContains('พาไป');
        if (walkBtn) {
            walkBtn.click();
            await sleep(5000);
        }

        const sellTab = document.querySelector('button[data-tab="sell"]');
        if (sellTab && !sellTab.classList.contains('on')) {
            sellTab.click();
            await sleep(600);
        }

        const sellAllBtn = findButton(/Sell All/i);
        if (sellAllBtn) {
            sellAllBtn.click();
            await sleep(1000);

            const confirmBtn = findButton(/Press again|กดอีกครั้ง|กดซ้ำ/i);
            if (confirmBtn) {
                confirmBtn.click();
                await sleep(1500);
            }
        }

        const closeBtns = document.querySelectorAll('[data-sqb="close"]');
        closeBtns.forEach(b => { if (isVisible(b)) b.click(); });

        log('ขายของสำเร็จ');
    }

    async function repairEquipment() {
        updateStatus('ซ่อมของ...');

        if (!getCurrentMap().includes('Camp')) {
            await warpToCamp();
        }

        if (isAutoOn()) {
            const autoBtn = document.querySelector('#sq button[data-a="autoT"]');
            if (autoBtn) { autoBtn.click(); await sleep(800); }
        }

        const craftBtn = document.querySelector('#sq button[data-a="Y"]');
        if (craftBtn) { craftBtn.click(); await sleep(1500); }

        const repairBtn = findButton(/Repair All/i);
        if (repairBtn) {
            repairBtn.click();
            await sleep(2000);
        }

        const closeBtn = document.querySelector('#sq [data-sq="craft"] [data-sqb="close"]');
        if (closeBtn) closeBtn.click();

        log('ซ่อมของสำเร็จ');
    }

    async function startAuto() {
        updateStatus('เริ่ม AUTO...');

        const autoBtn = document.querySelector('#sq button[data-a="auto"]');
        if (autoBtn) { autoBtn.click(); await sleep(1500); }

        const startBtn = findButton(/Start Farming|เริ่มฟาร์ม/i);
        if (startBtn) {
            startBtn.click();
            await sleep(2000);
        }

        log('AUTO เริ่มแล้ว');
    }

    // =========================================================
    // Main Loop (ไม่เช็กยา/เลือด/มานา)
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
            STATE.mapName = mapName || 'Pumpkin Patch';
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

    log('AutoFarm v1.1 พร้อมใช้งาน (ไม่ใช้ยา/เลือด/มานา)');
})();