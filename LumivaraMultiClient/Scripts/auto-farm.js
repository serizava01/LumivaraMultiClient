/**
 * Auto Farm Helper v1.0
 * ฟีเจอร์: สแกนแมพ, วาร์ป, ขายของ, ซ่อมของ, รีสตาร์ท AUTO
 */
(function () {
    'use strict';
    if (window.__autoFarmInstalled) return;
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
        retryDelayMs: 10000,
        checkIntervalMs: 5000,
        actionTimeoutMs: 30000
    };

    // =========================================================
    // Helpers
    // =========================================================
    function isVisible(el) {
        return el && el.getClientRects().length > 0 && getComputedStyle(el).visibility !== 'hidden';
    }

    function findButton(pattern, scope) {
        scope = scope || document;
        return [...scope.querySelectorAll('button')].find(b =>
            !b.disabled && isVisible(b) && pattern.test(b.innerText.trim())
        );
    }

    function findButtonContains(text, scope) {
        scope = scope || document;
        return [...scope.querySelectorAll('button')].find(b =>
            !b.disabled && isVisible(b) && b.innerText.includes(text)
        );
    }

    function sleep(ms) { return new Promise(r => setTimeout(r, ms)); }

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
    // Read Game State
    // =========================================================
    function getWeight() {
        const el = document.querySelector('#sq [data-f="wt"]');
        if (!el) return 0;
        const match = el.textContent.replaceAll(',', '').match(/(\d+)\s*\/\s*(\d+)/);
        return match && Number(match[2]) > 0 ? Number(match[1]) / Number(match[2]) * 100 : 0;
    }

    function getDurability() {
        const match = document.body.innerText.match(/Weapon durability\s+(\d{1,3})\s*%/i);
        return match ? Number(match[1]) : 100;
    }

    function isDead() {
        return !!findButtonContains('Return to Camp');
    }

    function isAutoOn() {
        const el = document.querySelector('#sq button[data-a="autoT"] [data-f="afon"]');
        return el && !el.hidden && el.getClientRects().length > 0;
    }

    function getCurrentMap() {
        const el = document.querySelector('#sq [data-f="zone"]');
        return el ? el.textContent.trim() : '';
    }

    // =========================================================
    // Map Scanner (สแกนรายชื่อแมพจาก World Map)
    // =========================================================
    async function scanMaps() {
        log('เริ่มสแกนแมพ...');
        updateStatus('สแกนแมพ...');

        // 1. เปิด World Map
        const mapBtn = document.querySelector('#sq button[data-a="M"]');
        if (!mapBtn) {
            throw new Error('ไม่พบปุ่ม World Map');
        }
        mapBtn.click();
        await sleep(1500);

        // 2. รอ Map Panel เปิด
        const mapPanel = document.querySelector('#sq [data-sq="map"]');
        if (!mapPanel || !isVisible(mapPanel)) {
            throw new Error('World Map ไม่เปิด');
        }

        // 3. อ่าน Region Tabs
        const regions = [...mapPanel.querySelectorAll('button.tab[data-r]')]
            .filter(b => isVisible(b))
            .map(b => ({ id: b.dataset.r, name: b.innerText.trim() }));

        if (!regions.length) {
            throw new Error('ไม่พบ Region Tabs');
        }

        const maps = [];

        // 4. สแกนแต่ละ Region
        for (const region of regions) {
            updateStatus(`สแกน ${region.name}...`);
            try {
                const regionBtn = [...mapPanel.querySelectorAll('button.tab[data-r]')]
                    .find(b => b.dataset.r === region.id && isVisible(b));
                if (regionBtn && !regionBtn.classList.contains('on')) {
                    regionBtn.click();
                    await sleep(800);
                }

                // 5. อ่าน Pins ใน Region นี้
                const pins = [...mapPanel.querySelectorAll('button.mw-pin[data-map]')]
                    .filter(b => isVisible(b) && !b.disabled);

                for (const pin of pins) {
                    const label = pin.querySelector('.mw-tag b')?.textContent ||
                        pin.getAttribute('aria-label') ||
                        pin.title ||
                        pin.textContent;
                    if (!label) continue;

                    // คลิกที่ Pin เพื่ออ่านรายละเอียด
                    pin.click();
                    await sleep(400);

                    const info = mapPanel.querySelector('[data-f="info"]');
                    let level = null;
                    let fit = null;

                    if (info) {
                        const tags = [...info.querySelectorAll('.tag')].map(t => t.textContent.trim());
                        const lvMatch = tags.find(t => /Lv\.?\s*\d+/i.test(t));
                        if (lvMatch) level = lvMatch.match(/\d+/)?.[0];

                        if (tags.some(t => /Level fits/i.test(t))) fit = 'fit';
                        else if (tags.some(t => /outclass/i.test(t))) fit = 'hard';
                        else if (tags.some(t => /Too easy/i.test(t))) fit = 'easy';
                    }

                    maps.push({
                        name: label.trim(),
                        region: region.name,
                        regionId: region.id,
                        mapId: pin.dataset.map,
                        level: level ? Number(level) : null,
                        fit: fit
                    });
                }
            } catch (err) {
                log(`Error scanning ${region.name}: ${err.message}`);
            }
        }

        // 6. ปิด Map
        const closeBtn = mapPanel.querySelector('[data-sqb="close"]');
        if (closeBtn) closeBtn.click();

        log(`สแกนเสร็จ: ${maps.length} แมพ`);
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

        const campPin = [...document.querySelectorAll('button.mw-pin')].find(
            b => (b.getAttribute('aria-label') || b.title || '').includes('Forest Camp')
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
    // Main Loop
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
                if (weight >= CONFIG.sellAtWeightPct) {
                    await sellMaterials();
                    STATE.retryCount = 0;
                    continue;
                }

                const durability = getDurability();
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

                updateStatus(`ฟาร์ม (${getWeight().toFixed(0)}% | ${getDurability()}%)`);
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
                const maps = await scanMaps();
                return maps;
            } catch (err) {
                log(`Scan failed: ${err.message}`);
                notify('AUTO_FARM_LOG', { message: 'Scan failed: ' + err.message });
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
            Object.assign(CONFIG, opts);
            log('Config อัปเดต: ' + JSON.stringify(CONFIG));
        }
    };

    log('AutoFarm v1.0 พร้อมใช้งาน');
})();