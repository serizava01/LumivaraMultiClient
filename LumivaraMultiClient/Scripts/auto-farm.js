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
    // Map Scanner (wait-based + recursive dungeon scan)
    // =========================================================
    function mapLabelName(label) {
        return (label || '')
            .replace(/(?:\s*·\s*|\s+)(?:No monsters|ไม่มีมอนสเตอร์)\s*$/iu, '')
            .replace(/\s*·\s*(?:Lv\b|Safe\b).*|\s+Lv\s*\d+.*$/is, '')
            .trim();
    }

    function getMapButtonName(button) {
        const label = button.querySelector('.mw-tag b')?.textContent ||
            button.getAttribute('aria-label') || button.title || button.textContent || '';
        return mapLabelName(label);
    }

    function getMapHeadingName(mapPanel) {
        const heading = mapPanel.querySelector('[data-f="info"] > :first-child > .th');
        if (!heading) return '';
        const directText = [...heading.childNodes]
            .filter(node => node.nodeType === 3)
            .map(node => node.textContent).join('');
        return mapLabelName(directText || heading.textContent || '');
    }

    async function waitForMap(check, timeoutMs, errorMessage) {
        const deadline = performance.now() + timeoutMs;
        while (performance.now() < deadline) {
            const result = check();
            if (result) return result;
            await sleep(50);
        }
        throw new Error(errorMessage);
    }

    function getRegionTabs(mapPanel) {
        return [...mapPanel.querySelectorAll('button.tab[data-r], [role="tab"][data-r]')]
            .filter(isVisible);
    }

    function getMapPins(mapPanel) {
        return [...mapPanel.querySelectorAll('button.mw-pin[data-map], .mw-pin[data-map]')]
            .filter(b => isVisible(b) && !b.disabled && !b.classList.contains('disabled'));
    }

    function getDungeonButtons(mapPanel) {
        return [...mapPanel.querySelectorAll('[data-f="info"] button[data-map]')]
            .filter(b => isVisible(b) && !b.disabled && !b.classList.contains('disabled'));
    }

    async function openMapDetails(mapPanel, button) {
        const expected = getMapButtonName(button);
        if (!expected) return null;
        button.click();
        const expectedKey = normalizeMapName(expected);
        return await waitForMap(() => {
            if (!mapPanel.isConnected || !isVisible(mapPanel)) {
                throw new Error('World Map ถูกปิดระหว่างสแกน');
            }
            const actual = getMapHeadingName(mapPanel);
            return actual && normalizeMapName(actual) === expectedKey ? actual : null;
        }, 2500, 'รายละเอียดแผนที่ยังไม่ขึ้น: ' + expected);
    }

    function readMapDetails(mapPanel) {
        const info = mapPanel.querySelector('[data-f="info"]');
        const infoText = info ? (info.textContent || '') : '';
        const tags = info ? [...info.querySelectorAll('.tag')].map(t => (t.textContent || '').trim()) : [];
        const levelTag = tags.find(t => /^(?:Lv\.?|Level|เลเวล)\s*\d+/i.test(t)) ||
            infoText.match(/(?:Lv\.?|Level|เลเวล)\s*\d+(?:\s*[-–—]\s*\d+)?/i)?.[0] || '';
        const levelMatch = levelTag.match(/\d+/);
        const fitTag = tags.find(t => /Level fits you right now|Monsters still outclass you|Too easy, low EXP|เลเวลเหมาะกับเราตอนนี้|มอนยังเก่งกว่าเราไป|ง่ายไปแล้ว EXP น้อย/i.test(t)) || infoText;
        let fit = null;
        if (/Level fits you right now|เลเวลเหมาะกับเราตอนนี้/i.test(fitTag)) fit = 'fit';
        else if (/Monsters still outclass you|มอนยังเก่งกว่าเราไป/i.test(fitTag)) fit = 'hard';
        else if (/Too easy, low EXP|ง่ายไปแล้ว EXP น้อย/i.test(fitTag)) fit = 'easy';

        const locked = /\blocked\b|\brequires?\b|\bunlock\b|ยังไม่ปลดล็อก|ต้องปลดล็อก/i.test(infoText);
        const hasDrops = !!(info && info.querySelector('button[data-go="drops"], [data-go="drops"]'));
        return {
            level: levelMatch ? Number(levelMatch[0]) : null,
            fit: fit,
            locked: locked,
            hasDrops: hasDrops
        };
    }

    async function scanMaps() {
        log('เริ่มสแกนแมพจาก World Map...');
        updateStatus('กำลังเปิด World Map...');

        const mapBtn = document.querySelector('#sq button[data-a="M"]');
        if (!mapBtn) throw new Error('ไม่พบปุ่ม World Map');

        let mapPanel = document.querySelector('#sq [data-sq="map"]');
        const wasOpen = !!(mapPanel && isVisible(mapPanel));
        const originalRegion = wasOpen
            ? (getRegionTabs(mapPanel).find(b => b.classList.contains('on'))?.dataset.r || null)
            : null;

        if (!wasOpen) {
            mapBtn.click();
            mapPanel = await waitForMap(() => {
                const panel = document.querySelector('#sq [data-sq="map"]');
                return panel && isVisible(panel) ? panel : null;
            }, 5000, 'World Map ไม่เปิดภายในเวลาที่กำหนด');
        }

        const rawMaps = [];
        const foundKeys = new Set();
        let scanError = null;

        try {
            const regions = getRegionTabs(mapPanel).map(b => ({
                id: b.dataset.r,
                name: (b.innerText || b.textContent || '').trim()
            })).filter(r => r.id);
            if (!regions.length) throw new Error('ไม่พบ Region Tabs');

            async function selectRegion(regionId) {
                const tab = getRegionTabs(mapPanel).find(b => b.dataset.r === regionId);
                if (!tab) throw new Error('ไม่พบ Region: ' + regionId);
                if (!tab.classList.contains('on')) tab.click();
                await waitForMap(() => {
                    const current = getRegionTabs(mapPanel).find(b => b.dataset.r === regionId);
                    return current && current.classList.contains('on') && getMapPins(mapPanel).length;
                }, 3500, 'โหลดแผนที่ใน Region ไม่สำเร็จ: ' + regionId);
            }

            async function reopenPath(region, path) {
                await selectRegion(region.id);
                let button = getMapPins(mapPanel).find(b => b.dataset.map === path[0]);
                if (!button) throw new Error('ไม่พบแผนที่ต้นทาง: ' + path[0]);
                await openMapDetails(mapPanel, button);
                for (let i = 1; i < path.length; i++) {
                    button = await waitForMap(() => getDungeonButtons(mapPanel).find(b => b.dataset.map === path[i]),
                        2500, 'ไม่พบชั้น/ดันเจี้ยน: ' + path[i]);
                    await openMapDetails(mapPanel, button);
                }
            }

            for (const region of regions) {
                updateStatus('กำลังสแกน ' + region.name + '...');
                try {
                    await selectRegion(region.id);
                    const rootIds = getMapPins(mapPanel).map(b => b.dataset.map).filter(Boolean);
                    const visited = new Set();

                    async function readBranch(button, parents) {
                        const id = button.dataset.map;
                        if (!id || visited.has(id)) return;
                        const name = await openMapDetails(mapPanel, button);
                        if (!name) return;
                        visited.add(id);
                        const path = parents.concat([id]);
                        const stats = readMapDetails(mapPanel);

                        // เฉพาะแผนที่ที่มีรายการ Drops/มอนสเตอร์เท่านั้นที่เป็นจุดฟาร์ม
                        if (stats.hasDrops) {
                            const key = region.id + '|' + path.join('/');
                            if (!foundKeys.has(key)) {
                                foundKeys.add(key);
                                rawMaps.push({
                                    name: name,
                                    region: region.name,
                                    regionId: region.id,
                                    mapId: id,
                                    path: path,
                                    level: stats.level,
                                    fit: stats.fit,
                                    locked: stats.locked,
                                    canFarm: !stats.locked && stats.fit !== 'hard'
                                });
                            }
                        }

                        const childIds = getDungeonButtons(mapPanel).map(b => b.dataset.map).filter(Boolean);
                        for (const childId of childIds) {
                            if (visited.has(childId)) continue;
                            const child = getDungeonButtons(mapPanel).find(b => b.dataset.map === childId);
                            if (child) {
                                await readBranch(child, path);
                                // การเลือกชั้นลูกทำให้รายละเอียดของ parent ถูกแทนที่ ต้องเปิด path เดิมใหม่
                                await reopenPath(region, path);
                            }
                        }
                    }

                    for (const id of rootIds) {
                        if (visited.has(id)) continue;
                        const pin = getMapPins(mapPanel).find(b => b.dataset.map === id);
                        if (pin) await readBranch(pin, []);
                    }
                } catch (err) {
                    log('สแกน Region ' + region.name + ' ไม่สำเร็จ: ' + err.message);
                }
            }
        } catch (err) {
            scanError = err;
        } finally {
            // คืนหน้าต่างแผนที่ให้ใกล้เคียงสถานะก่อนเริ่มสแกน
            try {
                if (wasOpen && originalRegion) {
                    const tab = getRegionTabs(mapPanel).find(b => b.dataset.r === originalRegion);
                    if (tab && !tab.classList.contains('on')) tab.click();
                } else if (!wasOpen) {
                    const closeBtn = mapPanel && mapPanel.querySelector('[data-sqb="close"]');
                    if (closeBtn && isVisible(closeBtn)) closeBtn.click();
                }
            } catch (restoreError) {
                log('คืนสถานะ World Map ไม่สำเร็จ: ' + restoreError.message);
            }
        }

        if (scanError) throw scanError;
        if (!rawMaps.length) throw new Error('ไม่พบแผนที่ที่มีรายการมอนสเตอร์/Drops');

        updateStatus('กำลังเทียบข้อมูล Wiki...');
        const wikiMaps = await fetchWikiMaps();
        const wikiByKey = new Map();
        for (const w of wikiMaps) {
            const key = normalizeMapName(w.wikiName);
            if (key && !wikiByKey.has(key)) wikiByKey.set(key, w);
        }

        const maps = rawMaps.map(m => {
            const key = normalizeMapName(m.name);
            let wikiMatch = wikiByKey.get(key) || null;
            if (!wikiMatch && key.length >= 3) {
                for (const [wikiKey, wikiValue] of wikiByKey.entries()) {
                    if (wikiKey.length >= 3 && (wikiKey.includes(key) || key.includes(wikiKey))) {
                        wikiMatch = wikiValue;
                        break;
                    }
                }
            }
            return {
                name: m.name,
                region: m.region,
                regionId: m.regionId,
                mapId: m.mapId,
                path: m.path,
                level: m.level !== null ? m.level : (wikiMatch ? wikiMatch.wikiLevel : null),
                fit: m.fit,
                locked: m.locked,
                canFarm: m.canFarm,
                inWiki: !!wikiMatch,
                wikiName: wikiMatch ? wikiMatch.wikiName : null,
                wikiLevel: wikiMatch ? wikiMatch.wikiLevel : null
            };
        });

        const farmableCount = maps.filter(x => x.canFarm).length;
        log('สแกนเสร็จ: ' + maps.length + ' แมพ (ไปฟาร์มได้ ' + farmableCount + ' แมพ, พบใน Wiki ' + maps.filter(x => x.inWiki).length + ' แมพ)');
        notify('AUTO_FARM_MAPS', { maps: maps });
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