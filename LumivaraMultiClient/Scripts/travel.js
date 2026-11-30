(() => {
 'use strict';
 const text=x=>typeof x==='string'?x.slice(0,240):'';
 function miningLevel(n){
  const p=n.game&&n.game.player;
  if(!p||!n.Life||typeof n.Life.lvOf!=='function')return null;
  try{const lv=n.Life.lvOf(p,'mine');return Number.isInteger(lv)&&lv>=1?lv:null;}catch(e){return null;}
 }
 function miningBlock(n,id,level){
  if(id===n.game.mapId)return '';
  const map=(n.MAPS||{})[id]||{},floor=n.S2Mines&&n.S2Mines.FLOORS&&n.S2Mines.FLOORS[id];
  const label=String(map.lvText||'').replace(/[๐-๙]/g,c=>String(c.charCodeAt(0)-0x0e50));
  const tag=/(?:ขุดแร่|ขุด|ทำเหมือง|\bmining\b)\s*(?:lv\.?|level|เลเวล|ระดับ)?\s*[:≥]?\s*(\d+)/i.exec(label);
  if(!floor&&!tag&&!/^(quarry|silver|meteor)\d+$/.test(id))return '';
  const need=Number(floor&&floor.mineLv!=null?floor.mineLv:tag?tag[1]:NaN),name=map.name||id;
  if(!Number.isInteger(need)||need<1)return name+' · รอข้อมูลเงื่อนไขขุดแร่ของชั้นนี้';
  if(level===undefined)level=miningLevel(n);
  if(level!==null&&level>=need)return '';
  return name+' ต้องใช้ขุดแร่ Lv '+need+' · '+(level===null?'รอสถานะขุดแร่ของตัวละคร':'ตอนนี้ Lv '+level);
 }
  function weeklyIds(n){
    const ids=n.Econ?.week?.();
    return Array.isArray(ids)?[...new Set(ids.filter(id=>typeof id==='string'&&Object.hasOwn(n.MATERIALS||{},id)))]:[];
  }
  function weeklySources(n,id){
    if(!weeklyIds(n).includes(id))throw Error('รายการรับซื้อประจำสัปดาห์เปลี่ยนแล้ว · เลือกไอเท็มอีกครั้ง');
    if(typeof n.MapDrops?.whereOf!=='function')throw Error('เกมยังโหลดข้อมูลแหล่งดรอปไม่ครบ · กดไอเท็มเพื่อลองอีกครั้ง');
    const maps=new Map();
    for(const row of n.MapDrops.whereOf(id)||[]){
      for(const place of row.maps||[]){
        const m=n.MAPS?.[place.id];
        if(!m||m.secret||m.pvp)continue;
        if(!maps.has(place.id))maps.set(place.id,{id:place.id,name:text(m.name)||place.id,monsters:new Set()});
        maps.get(place.id).monsters.add(text(row.name)||row.sp);
      }
    }
    return {maps:Array.from(maps.values(),m=>({...m,monsters:[...m.monsters]})),
      note:maps.size?'':(n.matSource?.(id)||'เกมไม่ได้ระบุแผนที่ดรอปของชิ้นนี้')};
  }

 const panelHTML=`<style>
 :host{all:initial;position:fixed;right:12px;top:12px;z-index:2147483645;display:block;width:min(404px,calc(100vw - 24px));font:14px/1.5 "Leelawadee UI",Tahoma,sans-serif;color:#203757;color-scheme:light}
 *{box-sizing:border-box}[hidden]{display:none!important}.pane{background:#fff;border:1px solid #95aacc;border-radius:7px;box-shadow:0 8px 32px #10264160;overflow:hidden;max-height:calc(100vh - 24px);display:flex;flex-direction:column}
 header{background:#243f83;color:white;display:flex;align-items:center;justify-content:space-between;padding:6px 11px;font-weight:bold}
 section{padding:12px;overflow:auto;overscroll-behavior:contain}
 button,input,select{font:inherit}button{border:1px solid #9fb4d2;background:white;border-radius:4px;color:#214477;padding:5px 9px;cursor:pointer}
 button:disabled{color:#64748a;background:#eff2f6;cursor:default}button:focus-visible,input:focus-visible,select:focus-visible{outline:2px solid #2463c9;outline-offset:1px}
 button.primary:enabled{background:#2458a9;border-color:#204d95;color:white}
 header button{padding:0 8px;font-size:18px;color:white;border-color:#819ad0;background:transparent}
 small{font-size:12px;color:#4c6078}.home{display:flex;gap:10px;align-items:center}.week{margin:12px 0;padding:9px;background:#fff8e8;border:1px solid #dfbc69;border-radius:4px;color:#70480b}
 #offers{display:flex;gap:4px;flex-wrap:wrap}.week strong{display:block;margin-bottom:5px}.week button{font-size:12px;display:inline-flex;align-items:center;gap:3px;border-color:#d1b377;padding:3px 6px}
 .week img{width:22px;height:22px;object-fit:contain}.week button[aria-pressed=true]{background:#e7efff;border-color:#3065ad}.week small{display:block;margin-top:5px}
 label{display:block;font-weight:600;font-size:13px;margin:8px 0 2px}input,select{width:100%;padding:6px;border:1px solid #9eb3d3;border-radius:4px;background:white;color:#233a59}#go{margin-top:8px}#status{display:block;margin:6px 0 0}#status:empty{display:none}
 </style><div class="pane" role="dialog" aria-labelledby="title">
 <header><span id="title">เดินทางไปแมป</span><button id="close" aria-label="ปิดแผงเดินทาง">×</button></header><section>
 <div class="home"><button class="primary" id="home">วาร์ปกลับค่าย</button><small id="homeNote"></small></div>
 <div class="week"><strong>ลุงโกโก้รับซื้อสัปดาห์นี้ ×1.5</strong><div id="offers"></div><small id="source"></small></div>
 <label for="query">ค้นหาปลายทาง</label><input id="query" type="search" placeholder="พิมพ์ชื่อแมปหรือรหัส" autocomplete="off">
 <div id="choices" hidden><label id="mapLabel" for="maps">แมปที่พบ</label><select id="maps"></select>
 <button id="go" class="primary">เดินทาง</button></div><small id="status" role="status"></small></section></div>`;

 let host,ui,timer,owner,world,from,selected='',offerKey='',sources=[],quote=null,homeQuote=null;
 let notice='',lastWarp=null,pathCache=null,listedMaps=null;
 const field=id=>ui.getElementById(id);
 const norm=s=>String(s||'').normalize('NFKC').trim().toLocaleLowerCase('th');
 const money=v=>v?v.toLocaleString('th-TH')+' เหรียญ':'ฟรี';
 function session(){
  const n=window.NC,g=n?.game,w=n?.OnlineWorld,self=w?.snap?.self;
  const who=w?.me||self?.id;
  if(!who||!self||!g?.player||!w.ready||n.Online?.status!=='online'||w.snap.mapId!==g.mapId)return null;
  return {n,g,w,self,who,here:g.mapId};
 }
 function pathAllowed(s,id,fresh){
  const lv=miningLevel(s.n),key=[s.here,id,lv];
  if(!fresh&&pathCache?.maps===s.n.MAPS&&pathCache.key.every((v,i)=>v===key[i]))return pathCache.result;
  const steps=s.n.MapRoute?.pathTo?.(s.here,id);
  let result={note:'ยังไม่มีเส้นทางเดินไปแมปนี้'};
  if(typeof s.n.Travel?.go==='function'&&Array.isArray(steps)&&steps.length>=2&&steps[0]===s.here&&steps.at(-1)===id){
   const blocked=steps.slice(1).map(step=>miningBlock(s.n,step,lv)).find(Boolean);
   result=blocked?{note:blocked}:{mode:'walk'};
  }
  pathCache={maps:s.n.MAPS,key,result};return result;
 }
 function plan(s,id,home,fresh=false){
  if(!s)return {note:'เข้าเล่นตัวละครเพื่อเดินทาง'};
  const {n,g,w,self,who,here}=s,m=n.MAPS?.[id];
  if(!m||m.pvp||m.secret)return {note:'ไม่พบจุดหมายที่เดินทางได้'};
  if(here===id)return {note:'อยู่ที่'+(m.name||id)+'แล้ว'};
  if(g.player.dead>0||g.player.hp<=0||self.dead>0||self.hp===0)return {note:'ฟื้นตัวละครก่อนเดินทาง'};
  if(lastWarp?.world.deref()===w&&lastWarp.who===who&&lastWarp.from===here&&Date.now()-lastWarp.time<15000)return {note:'รอเกมยืนยันการวาร์ป'};
  if(n.Travel?.on||n.QuestAuto?.on||n.AutoPremium?.trip?.())return {note:'รอการเดินทางเดิมสิ้นสุด'};
  const gate=miningBlock(n,id);
  if(gate)return {note:gate};
  const fare=self.travel?.costs?.[id],visited=self.econ?.visited?.[id];
  if(visited&&typeof n.Econ?.warp==='function'&&Number.isFinite(fare)&&fare>=0&&Number.isFinite(self.coins)&&self.coins>=fare)
   return {mode:'warp',fare};
  if(home){
   if(!self.econ?.visited||!Number.isFinite(self.coins))return {note:'รอข้อมูลวาร์ปจากเกม'};
   if(!visited)return {note:'ยังไม่ปลดวาร์ปกลับค่าย'};
   return {note:Number.isFinite(fare)&&self.coins<fare?'เหรียญไม่พอ · '+money(fare):'ยังวาร์ปกลับค่ายไม่ได้'};
  }
  return pathAllowed(s,id,fresh);
 }
 function paintOffers(s,ids){
  const key=JSON.stringify([selected,...ids]);if(offerKey===key)return;
  offerKey=key;const box=field('offers');box.replaceChildren();
  for(const id of ids){
   const b=document.createElement('button'),name=s.n.MATERIALS[id].name||id;
   b.setAttribute('aria-pressed',String(id===selected));
   const url=s.n.matIcon?.(id);
   if(url){const img=document.createElement('img');img.alt='';img.src=url;img.onerror=()=>img.remove();b.append(img);}
   b.append(document.createTextNode(name));b.onclick=()=>pick(id);box.append(b);
  }
  if(!selected)field('source').textContent=ids.length?'เลือกไอเท็มเพื่อดูแมปและมอนสเตอร์ที่ดรอป':'รอรายการจากร้านลุงโกโก้';
 }
 function list(s){
  const q=norm(field('query').value),sel=field('maps');
  const names=s?.n.MAPS||{};
  let matches=selected?sources:[];
  if(!selected&&q)matches=Object.keys(names).filter(id=>names[id]&&!names[id].pvp&&!names[id].secret&&
    (norm(names[id].name).includes(q)||norm(id).includes(q))).map(id=>({id,name:names[id].name||id}))
    .sort((a,b)=>Number(norm(b.name)===q||norm(b.id)===q)-Number(norm(a.name)===q||norm(a.id)===q)||a.name.localeCompare(b.name,'th'));
  sel.replaceChildren(...matches.map(m=>new Option(m.name,m.id)));
  field('choices').hidden=!matches.length;field('mapLabel').textContent=selected?'แมปที่ดรอป':'แมปที่พบ';
  if(q&&!matches.length)notice='ไม่พบแมปที่ตรงกับคำค้น';
  listedMaps=s?.n.MAPS;
 }
 function pick(id){
  const s=session();if(!s){sync();return;}
  selected=id;field('query').value='';sources=[];notice='';
  try{const r=weeklySources(s.n,id);sources=r.maps;field('source').textContent=r.note;}
  catch(e){field('source').textContent=e.message;}
  list(s);sync();
 }
 function sync(){
  if(!host)return;
  const s=session();
  if(s?.who!==owner||s?.w!==world){
   selected='';offerKey='';sources=[];notice='';pathCache=null;field('query').value='';
   owner=s?.who;world=s?.w;list(s);
  }
  if(s?.here!==from){from=s?.here;notice='';pathCache=null;}
  const ids=s?weeklyIds(s.n):[];
  if(selected&&!ids.includes(selected)){selected='';sources=[];notice='รายการรับซื้อเปลี่ยนแล้ว';list(s);}
  if(s?.n.MAPS!==listedMaps)list(s);
  paintOffers(s,ids);
  const id=field('maps').value;
  homeQuote=plan(s,'camp',true);field('home').disabled=!homeQuote.mode;
  field('homeNote').textContent=homeQuote.mode?money(homeQuote.fare):homeQuote.note;
  quote=id?plan(s,id,false):null;
  field('go').disabled=!quote?.mode;
  field('go').textContent=quote?.mode==='warp'?'วาร์ป · '+money(quote.fare):quote?.mode==='walk'?'เดินไปแมปนี้':'เดินทาง';
  const m=selected&&sources.find(x=>x.id===id);
  if(m)field('source').textContent='ดรอปจาก '+m.monsters.join(' · ');
  field('status').textContent=notice||quote?.note||'';
 }
 function go(home){
  const s=session(),id=home?'camp':field('maps').value,shown=home?homeQuote:quote;
  if(!s||s.w!==world||s.who!==owner||s.here!==from||!shown?.mode){sync();return;}
  try{
   if(!home&&selected&&!weeklySources(s.n,selected).maps.some(m=>m.id===id))throw Error('แหล่งดรอปเปลี่ยนแล้ว');
   const current=plan(s,id,home,true);
   if(current.mode!==shown.mode||current.fare!==shown.fare)throw Error(current.note||'ค่าเดินทางเปลี่ยนแล้ว · ตรวจราคาก่อนกดอีกครั้ง');
   const name=s.n.MAPS[id].name||id;
   if(current.mode==='warp'){
    if(!s.n.Econ.warp(s.g,id))throw Error('เกมยังไม่อนุญาตให้วาร์ป');
    lastWarp={world:new WeakRef(s.w),who:s.who,from:s.here,time:Date.now()};
    notice='ส่งคำขอวาร์ปไป'+name+'แล้ว';
   }else{
    if(!s.n.Travel.go(s.g,{map:id,x:0,y:0,r:1e9,name}))throw Error('เกมยังเริ่มเดินไม่ได้');
    notice='กำลังเดินไป'+name;
   }
  }catch(e){notice=e.message;}
  sync();
 }
 function close(){
  clearInterval(timer);host?.remove();host=ui=timer=null;
  world=owner=from=pathCache=listedMaps=quote=homeQuote=null;
  selected=notice=offerKey='';sources=[];
 }
 function toggle(){
  if(host){close();return;}
  host=document.createElement('div');host.id='nc-lite-travel';
  ui=host.attachShadow({mode:'open'});ui.innerHTML=panelHTML;document.body.append(host);
  for(const type of ['keydown','keyup','pointerdown','mousedown','click','dblclick','wheel'])
   ui.addEventListener(type,e=>e.stopPropagation());
  field('close').onclick=close;field('home').onclick=()=>go(true);field('go').onclick=()=>go(false);
  field('query').oninput=()=>{notice='';selected='';sources=[];offerKey='';list(session());sync();};
  field('maps').onchange=()=>{notice='';sync();};
  sync();timer=setInterval(sync,1200);field('close').focus();
 }
 function shortcut(e){
  const target=e.composedPath()[0],editing=target?.isContentEditable||target?.matches?.('input,textarea,select,[role="textbox"]');
  if(e.isComposing||e.ctrlKey||e.altKey||e.metaKey||e.shiftKey)return;
  if(e.key==='Escape'&&host||e.key==='Delete'&&!editing){
   e.preventDefault();e.stopImmediatePropagation();if(!e.repeat){if(e.key==='Escape')close();else toggle();}
  }
 }
 function market(){
  try{window.NightcampMarketSearch.open(window.NC);close();}
  catch(e){if(!host)toggle();notice=e.message;sync();}
 }
 window.NCMapMarketLite={toggle,market,shortcut};
 window.addEventListener('pagehide',close);
})();
