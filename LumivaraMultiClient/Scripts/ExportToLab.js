(function grab(LAB) {
    var W = window, N = W.NC, O = N && N.Online, s = O && O.snap && O.snap.self;
    if (!s || !s.job) {
        alert("ส่งบิลด์เข้าห้องแล็บ: กดปุ่มนี้ในหน้าเกม Night Camp หลังเข้าเกมและเข้าแมพแล้ว");
        return;
    }

    var pick = function (o, keys) {
        var r = {};
        if (o && typeof o === "object") for (var i = 0; i < keys.length; i++) if (o[keys[i]] !== undefined) r[keys[i]] = o[keys[i]];
        return r;
    };
    var read = function (k) { try { return JSON.parse(W.localStorage.getItem(k) || "null"); } catch (e) { return null; } };
    var bag = Array.isArray(O.bag) ? O.bag : [];
    var worn = {}, equip = {}, skills = {}, FASH = { hair: 1, fhat: 1, frobe: 1 }, k, i;

    for (k in s.wu || {}) for (i = 0; i < bag.length; i++) if (bag[i] && bag[i].u === s.wu[k]) { worn[k] = pick(bag[i], ["id", "rows", "ref", "g", "taint", "rv", "dm"]); break; }
    for (k in s.equip || {}) s.equip[k] && !FASH[k] && (equip[k] = { id: s.equip[k] });
    for (k in s.skills || {}) { var v = s.skills[k], lv = typeof v === "number" ? v : v && v.lv; lv > 0 && (skills[k] = { lv }); }

    var auto = null;
    try { auto = N.Auto && N.Auto.set ? N.Auto.set : read("nightcamp.auto.v1"); } catch (e) { auto = null; }
    var prem = read("nightcamp.autoprem.v1");
    var name = String(s.name || "");
    var f = pick(s, ["job", "lv", "jobLv", "base", "derived", "hotbar", "buffs"]);
    f.name = name;
    f.skills = skills;
    f.equip = equip;
    f.worn = worn;
    f.buildLoot = pick(s.buildLoot, ["runes", "keystone", "relics", "relicsOn", "pas", "pas2", "pas3", "slots", "artV"]);

    var BL0 = s.buildLoot || {}, sl = Array.isArray(BL0.slots) ? BL0.slots : [], ap = {}, ac = {};
    for (i = 0; i < sl.length; i++) typeof sl[i] === "string" && (ap[sl[i]] = (BL0.artPts || {})[sl[i]] | 0, ac[sl[i]] = (BL0.arts || {})[sl[i]] | 0);
    f.buildLoot.artPts = ap;
    f.buildLoot.arts = ac;
    f.auto = pick(auto, ["skills", "skillOnly", "slots", "keepBuffs"]);
    prem && prem[name] && (f.autoPremium = {}, f.autoPremium[name] = pick(prem[name], ["skillMode", "skillOrder"]));
    f.at = new Date().toISOString();

    var pack = {
        tool: "JAMESMER Build Export",
        version: 1,
        at: f.at,
        me: { name: name, lv: s.lv, jobLv: s.jobLv, job: s.job },
        buildFull: f
    };

    var code = W.btoa(unescape(encodeURIComponent(JSON.stringify(pack)))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
    var url = LAB + "#m=" + code;

    // ลองเปิดในแท็บใหม่ (WebView2 + NewWindowRequested จะ intercept แล้วเปิดในเบราว์เซอร์ภายนอก)
    if (!W.open(url, "_blank")) {
        if (W.navigator.clipboard) {
            W.navigator.clipboard.writeText(url).then(function () {
                alert("เปิดหน้าต่างใหม่ไม่ได้ คัดลอกลิงก์แล้ว กรุณาวางในเบราว์เซอร์เอง");
            });
        } else {
            W.prompt("คัดลอกลิงก์นี้ไปเปิด", url);
        }
    }
})("https://wikimer.pages.dev/lab/");