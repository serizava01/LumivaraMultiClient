/* Category search for the game's central market. Only browsing controls are used. */
(function(root){
  'use strict';
  const categories = {
    all:'ทั้งหมด', card:'การ์ด', pet:'สัตว์เลี้ยง', rune:'รูน', weapon:'อาวุธ',
    gear:'ชุดและอุปกรณ์', fashion:'แฟชั่น', potion:'ยา', material:'วัสดุ', other:'อื่น ๆ'
  };
  const labels = {hat:'หมวก',top:'เสื้อ',pants:'กางเกง',shoes:'รองเท้า',shield:'โล่',
    acc:'เครื่องประดับ',glasses:'แว่น',cape:'ผ้าคลุม',robe:'ชุดคลุม'};
  const materialGroups={mon:'วัสดุมอน',monx:'ของดีจากมอน',wood:'ไม้',ore:'แร่และอัญมณี',
    farm:'ผลผลิตและเมล็ด',fish:'ปลา',el:'ธาตุ น้ำมัน กระสุน',food:'อาหารและยาบัฟ',etc:'อื่น ๆ'};
  const norm = s => String(s || '').normalize('NFKC').toLocaleLowerCase().replace(/\s+/g,' ').trim();
  const collator = new Intl.Collator('th',{numeric:true});
  const amount = value => Number(value).toLocaleString('th-TH');
  function category(n,kind,id,def){
    const tag=String(def.kindTh||'');
    if(kind==='pot') return 'potion';
    if(kind==='rune') return 'rune';
    if(kind==='item') return def.rarity==='fashion'?'fashion':def.slot==='weapon'?'weapon':'gear';
    if(n.BL?.arts?.isCard?.(id)||id.startsWith('bl_card_')||tag==='การ์ด'||tag.startsWith('การ์ดวิชา'))return 'card';
    if(id.startsWith('pc_')||tag==='สัตว์เลี้ยง')return 'pet';
    if(id.startsWith('fc_')||tag.startsWith('แฟชั่น'))return 'fashion';
    return kind==='mat'?'material':'other';
  }
  function entry(n,kind,id,def){
    const group=category(n,kind,id,def),name=def.name||id;
    const subgroup=group==='material'?n.CMarket?.matGroup?.(id)||'':'';
    const detail=def.kindTh||labels[def.slot]||materialGroups[subgroup]||'';
    const petId=group==='pet'&&id.startsWith('pc_')?id.slice(3):'';
    const info=petId&&n.PETS?.[petId];
    const tier=info&&n.petTier?.(petId)?.name;
    return {key:kind+':'+id,kind,id,group,subgroup,slot:def.slot,name,detail:[tier||detail,def.bound?'ผูกตัวละคร':''].filter(Boolean).join(' · '),icon:def.icon,
      terms:norm([id,name,categories[group],materialGroups[subgroup],labels[def.slot],detail,tier,info?.name].filter(Boolean).join(' '))};
  }
  function catalog(n){
    const index=new Map();
    const add=(kind,id,def)=>{if(id&&def){const row=entry(n,kind,id,def);index.set(row.key,row);}};
    for(const [id,def] of Object.entries(n.ITEMS||{})){
      if(def?.slot==='glasses' && n.MATERIALS?.['fc_'+id])continue;
      add('item',id,def);
    }
    for(const [id,def] of Object.entries(n.MATERIALS||{})){
      add(n.BL?.isRune?.(id)||id.startsWith('bl_rune_')?'rune':'mat',id,def);
    }
    for(const p of n.POT?.LIST||[])add('pot',p.id,p);
    return index;
  }
  function listings(n,index,cards,offers){
    for(const card of cards){
      if(!card||typeof card.key!=='string')continue;
      const match=/^(item|mat|rune|pot):([^:]+)$/.exec(card.key);
      if(!match)continue;
      const [,kind,id]=match;
      if(!index.has(card.key)){
        const def=(kind==='item'?n.ITEMS:kind==='pot'?n.POT?.DEF:n.MATERIALS)?.[id]||{};
        index.set(card.key,entry(n,kind,id,def));
      }
      if(Number.isFinite(card.cheapest)&&card.cheapest>0){
        offers.set(card.key,{price:card.cheapest,n:card.n,sellers:card.sellers,at:Date.now()});
      }
    }
  }
  function find(index,offers,group,query,live,sort,subgroup){
    const words=norm(query).split(' ').filter(Boolean);
    const candidates=live?Array.from(offers.keys(),key=>index.get(key)):Array.from(index.values());
    const rows=candidates.filter(row=>row&&
      (group==='all'||row.group===group)&&(!subgroup||row.subgroup===subgroup)&&words.every(w=>row.terms.includes(w)));
    return rows.sort((a,b)=>{
      if(live&&sort!=='name'){
        const delta=offers.get(a.key).price-offers.get(b.key).price;
        if(delta)return sort==='high'?-delta:delta;
      }
      return collator.compare(a.name,b.name)||collator.compare(a.key,b.key);
    });
  }

  const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
  // Native market replies redraw this element. Wake on that redraw, with a
  // short fallback for game versions which update state without repainting.
  function nextMarketUpdate(win){
    return new Promise(resolve=>{
      const observer=new MutationObserver(done);
      const timer=setTimeout(done,120);
      function done(){observer.disconnect();clearTimeout(timer);resolve();}
      observer.observe(win.querySelector('[data-f="main"]')||win,{childList:true});
    });
  }
  // Follow the market's listing pages for one item. A grouped price or grade
  // cannot tell how many option rows any of its individual pieces have.
  async function listingPages(n,win,sheet,valid,visit,pace){
    const state=n.CMarket.state;
    let previous=null;
    while(true){
      const end=Date.now()+12000;
      while(state().sheet===sheet&&n.SQ.isOpen('cmarket')&&
          (!Array.isArray(state().list)||state().list===previous)){
        if(Date.now()>=end)throw Error('ตลาดยังไม่ส่งรายละเอียดประกาศ');
        await nextMarketUpdate(win);
      }
      if(!valid()||state().sheet!==sheet||!n.SQ.isOpen('cmarket'))throw Error('ยกเลิกการอ่านประกาศแล้ว');
      const list=state().list;
      if(list.some(l=>!l||l.k+':'+l.itemId!==sheet.key))throw Error('รายการบนหน้าตลาดเปลี่ยนแล้ว');
      if(visit(list))return true;
      if(!(state().sheetTotal>list.length))return true;
      const more=win.querySelector('button[data-cgo="more"]');
      if(!more||more.disabled||(previous&&list.length<=previous.length))return false;
      previous=list;
      if(pace)await pace();
      if(!valid()||state().sheet!==sheet)throw Error('ยกเลิกการอ่านประกาศแล้ว');
      more.click();
    }
  }

  // Read the same grouped pages and use the same paging buttons a player sees.
  async function readShelves(n,win,valid,onPage,shelf='all',{startPage=0,reuse=false,term='',pace=()=>wait(350)}={}){
    const market=n.CMarket,state=()=>market.state();
    function check(){if(!valid()||!n.SQ.isOpen('cmarket'))throw Error('ยกเลิกการโหลดแล้ว');}
    async function ready(test){
      const until=Date.now()+12000;
      while(true){
        check();
        const s=state();
        if(!s.loading&&s.res&&test(s))return s;
        if(Date.now()>until)throw Error('ยังไม่ได้รับหน้าถัดไปจากตลาด กดโหลดใหม่ได้');
        await nextMarketUpdate(win);
      }
    }
    function press(selector){
      const button=win.querySelector(selector);
      if(!button||button.disabled)throw Error('ไม่พบปุ่มเปลี่ยนหน้าของตลาด');
      button.click();
    }
    async function change(selector,page){
      check();const prior=state().res;
      press(selector);
      await ready(s=>s.page===page&&s.res!==prior&&(!Number.isInteger(s.res.page)||s.res.page===page));
    }
    check();
    // Opening special shelves does not always produce a normal shelf response.
    if(state().loading)await ready(()=>true);
    const filters=state().f||{};
    if(Object.entries(filters).some(([key,v])=>!['sort','q'].includes(key)&&v!==''&&v!=null)){
      if(['hot','watch'].includes(state().shelf))await change('[data-cr="all"]',0);
      if(!win.querySelector('[data-cgo="clear"]'))press('[data-cgo="filters"]');
      await change('[data-cgo="clear"]',0);
      reuse=true;
    }
    if(state().f.q!==term){state().f.q=term;reuse=false;}
    if(state().shelf!==shelf)await change('[data-cr="'+shelf+'"]',0);
    else if(!reuse||state().page!==startPage||!Array.isArray(state().res?.cards)||
        Number.isInteger(state().res.page)&&state().res.page!==startPage){
      const prior=state().res;market.shelf(startPage);
      await ready(s=>s.res!==prior&&s.page===startPage);
    }
    const first=state().res,per=Number(first.per)||24,total=Number(first.total);
    if(!Number.isInteger(total)||total<0||!(per>0)||!Array.isArray(first.cards))throw Error('อ่านข้อมูลชั้นตลาดไม่ครบ');
    // Freeze the page budget at the first response. The market may change during a pass.
    const pages=Math.max(1,Math.ceil(total/per));let changed=false;
    const start=Math.min(startPage,pages-1);
    if(state().page!==start){
      check();const prior=state().res;market.shelf(start);await ready(s=>s.page===start&&s.res!==prior);
    }
    for(let page=start;page<pages;page++){
      if(page!==start){
        await pace();check();
        const next=win.querySelector('[data-cp="+"]');
        if(next?.disabled){changed=true;break;}
        await change('[data-cp="+"]',page);
      }
      check();const s=state(),r=s.res;
      if(s.page!==page||s.shelf!==shelf||!Array.isArray(r.cards))throw Error('หน้าตลาดเปลี่ยนระหว่างโหลด');
      if(Number(r.total)!==total||Number(r.per||per)!==per)changed=true;
      await onPage(r.cards,page+1,pages);
    }
    return {total,changed};
  }

  function create(n,win){
    n.SQ.css('companion-market-search', `
      #sq [data-sq="cmarket"] .nc-mkt-toggle {flex:none;padding:3px 10px;margin-inline:6px;border-radius:4px;background:#f3e5b2;color:#403013;font:inherit;font-size:12px;font-weight:700}
      #sq [data-sq="cmarket"].nc-mkt-open > [data-f="main"] {display:none!important}
      #sq [data-sq="cmarket"] .nc-mkt {--ink:#233957;--muted:#4c6078;--rule:#c7d4e4;--panel:#f5f8fc;--accent:#23519a;display:flex;flex:1;min-height:0;flex-direction:column;gap:8px;padding:12px;background:var(--panel);color:var(--ink);font:inherit;overflow:auto}
      #sq .nc-mkt [hidden], #sq [data-sq="cmarket"] .nc-mkt[hidden], #sq [data-sq="cmarket"].folded .nc-mkt {display:none!important}
      #sq .nc-mkt .nc-mkt-tools,#sq .nc-mkt .nc-mkt-groups,#sq .nc-mkt .nc-mkt-modes,#sq .nc-mkt .nc-mkt-pages {display:flex;align-items:center;gap:6px;flex-wrap:wrap}
      #sq .nc-mkt .nc-mkt-tools input {flex:1 1 180px;min-width:0}
      #sq .nc-mkt input,#sq .nc-mkt select {box-sizing:border-box;min-height:34px;background:#fff;border:1px solid var(--rule);border-radius:4px;padding:4px 8px;color:var(--ink);font:inherit}
      #sq .nc-mkt .bt {height:auto;min-height:29px;padding:4px 10px;font:inherit;font-size:13px;border:1px solid var(--rule);border-radius:4px;background:#fff;color:var(--ink);cursor:pointer}
      #sq .nc-mkt button[aria-pressed="true"] {background:var(--accent);border-color:var(--accent);color:white;font-weight:700}
      #sq .nc-mkt .nc-mkt-modes {border-top:1px solid var(--rule);padding-top:8px}
      #sq .nc-mkt .nc-mkt-status,#sq .nc-mkt small,#sq .nc-mkt .nc-mkt-pages {font-size:12px;color:var(--muted)}
      #sq .nc-mkt .nc-mkt-grid {display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,195px),1fr));gap:6px;align-content:start;overflow:auto;min-height:56px;flex:1;padding:2px}
      #sq .nc-mkt .nc-mkt-item {display:flex;align-items:center;gap:8px;padding:8px;text-align:start;min-width:0;background:#fff;color:var(--ink);border:1px solid var(--rule);border-radius:4px;cursor:pointer;font:inherit}
      #sq .nc-mkt .nc-mkt-item:hover {background:#eef4ff;border-color:#7994bf}
      #sq .nc-mkt .nc-mkt-item :is(strong,small,b) {display:block;line-height:1.3;overflow-wrap:anywhere}
      #sq .nc-mkt .nc-mkt-item strong {font-size:14px}
      #sq .nc-mkt .nc-mkt-price {color:#71500d;font-size:13px}
      #sq .nc-mkt .nc-mkt-icon {width:40px;height:40px;flex:none;display:grid;place-items:center;background:#eef2f7;border-radius:3px}
      #sq .nc-mkt .nc-mkt-icon img,#sq .nc-mkt .nc-mkt-icon canvas {width:36px;height:36px;object-fit:contain}
      #sq .nc-mkt .nc-mkt-empty {grid-column:1/-1;text-align:center;color:var(--muted);margin:24px}
      #sq .nc-mkt .nc-mkt-pages {justify-content:center}
      #sq .nc-mkt :focus-visible,#sq .nc-mkt-toggle:focus-visible {outline:2px solid #2966b3;outline-offset:1px}
    `);
    const node=(tag,text,cls)=>{const v=document.createElement(tag);if(text)v.textContent=text;if(cls)v.className=cls;return v;};
    const button=(text,fn)=>{const b=node('button',text,'ghost bt');b.type='button';b.onclick=fn;return b;};
    const toggle=button('ค้นหาตามหมวด',()=>shown?close(true):open());
    toggle.classList.add('nc-mkt-toggle');toggle.setAttribute('aria-expanded','false');
    const bar=win.querySelector('.tb');bar.insertBefore(toggle,bar.querySelector('[data-sqb]'));
    const box=node('section','','nc-mkt');box.hidden=true;box.setAttribute('aria-label','ค้นหาตลาดกลาง');
    win.append(box);
    const title=node('div','','nc-mkt-tools');
    const search=node('input');search.type='search';search.maxLength=120;search.placeholder='ค้นหาชื่อไอเท็มหรือรหัส';search.setAttribute('aria-label',search.placeholder);
    const order=node('select');order.setAttribute('aria-label','เรียงสินค้า');
    for(const [v,t] of [['low','ราคาต่ำสุดก่อน'],['high','ราคาสูงสุดก่อน'],['name','เรียงตามชื่อ']])order.add(new Option(t,v));
    title.append(search,order);
    const modes=node('div','','nc-mkt-modes'), all=button('รายชื่อทั้งหมด',()=>switchMode(false)),
      sale=button('วางขายอยู่',()=>switchMode(true)), reload=button('โหลดประกาศทุกหน้า',()=>busy?pauseLoad():load(cursor!==null));
    reload.title='อ่านประกาศจากทุกหน้าของตลาด';
    modes.append(all,sale,reload);
    const rail=node('div','','nc-mkt-groups'),chips=[];
    for(const [id,label] of Object.entries(categories)){
      const b=button(label,()=>{group=id;changeScope();});rail.append(b);chips.push([id,b]);
    }
    const sub=node('select');sub.setAttribute('aria-label','หมวดย่อยวัสดุ');sub.add(new Option('วัสดุทุกชนิด',''));
    for(const [id,name] of Object.entries(materialGroups))sub.add(new Option(name,id));
    sub.onchange=()=>{page=restorePage=0;draw();};rail.append(sub);
    const slot=node('select');slot.setAttribute('aria-label','ชนิดชุดและอุปกรณ์');
    slot.add(new Option('ชุดและอุปกรณ์ทุกชนิด',''));
    for(const [id,label] of Object.entries(labels))slot.add(new Option(label,id));
    slot.onchange=changeScope;rail.append(slot);
    const options=node('div','','nc-mkt-groups');
    options.setAttribute('role','group');options.setAttribute('aria-label','จำนวนออปชั่นต่อชิ้น');
    options.append(node('small','ออปชั่นต่อชิ้น'));
    const counts=new Map();
    for(const num of [null,0,1,2,3,4]){
      const chip=button(num===null?'ไม่จำกัด':num+' ออปชั่น',()=>{
        optionCount=num;page=0;
        if(num!==null)live=true;
        changeScope();
      });
      counts.set(num,chip);options.append(chip);
    }
    const status=node('div','','nc-mkt-status');status.setAttribute('role','status');status.setAttribute('aria-live','polite');
    const grid=node('div','','nc-mkt-grid');
    const nav=node('div','','nc-mkt-pages'),prev=button('‹ ก่อนหน้า',()=>{restorePage=0;page--;draw();}),next=button('ถัดไป ›',()=>{restorePage=0;page++;draw();});
    const label=node('span');nav.append(prev,label,next);
    box.append(title,rail,options,modes,status,grid,nav);
    let shown=false,group='all',live=false,page=0,index=new Map(),offers=new Map(),stamp='',note='',busy=false,token=0,owner=null,previousShelf=null;
    let optionCount=null,scope='',pieces=new Map(),scanSheet=null,worker=Promise.resolve();
    let cursor=null,doneKeys=new Set(),lastScanRead=0,mayReuse=true,resumeOnReturn=false,serverTerm='',typing=0;
    let scroll=0,outerScroll=0,restorePage=0,returnSheet=null,detailObserver=null,visibleRows='';
    let remember=false,windowWasHidden=false,openingDetail=false,restoreViewport=null,idleCleanup=0;
    const identity=()=>n.OnlineWorld?.me??n.game?.player;
    const draft=()=>['sell','mine'].includes(n.CMarket.state()?.sheet?.kind);
    const size=24;
    const message=msg=>{status.textContent=msg;};
    function stop(){clearTimeout(typing);token++;busy=false;}
    async function pace(){
      const left=lastScanRead+350-performance.now();
      if(left>0)await wait(left);
      lastScanRead=performance.now();
    }
    function pauseLoad(){
      stop();note='พักโหลด · ดูผลที่พบแล้วหรือกดโหลดต่อ';draw(true);
    }
    const prefKey=()=>typeof identity()==='string'||typeof identity()==='number'?'nightcamp.market.search.1:'+identity():null;
    function preferences(){
      try{const key=prefKey();return key?JSON.parse(localStorage.getItem(key)):null;}catch{return null;}
    }
    function saveView(){
      if(owner!==identity())return;
      if(shown&&!win.hidden){scroll=grid.scrollTop;outerScroll=box.scrollTop;}
      try{
        const key=prefKey();
        if(key)localStorage.setItem(key,JSON.stringify({remember,group,q:search.value,sub:sub.value,slot:slot.value,
          order:order.value,live,optionCount,page:Math.max(page,restorePage),scroll,outerScroll}));
      }catch{/* Browsing still works if local storage is unavailable. */}
    }
    function unwatchDetail(){
      detailObserver?.disconnect();detailObserver=null;returnSheet=null;
    }
    function closeScanSheet(){
      if(scanSheet&&owner===identity()&&!win.hidden&&n.CMarket.state().sheet===scanSheet)
        win.querySelector('button[data-cgo="unsheet"]')?.click();
      scanSheet=null;
    }
    function shelfForGroup(){
      const target=group==='weapon'?'s:weapon':group==='gear'&&slot.value?'s:'+slot.value:
        group==='potion'?'pot':group==='rune'?'rune':'all';
      return win.querySelector('[data-cr="'+target+'"]')?target:'all';
    }
    function scopeKey(){
      return optionCount===null?'summary:'+shelfForGroup():group==='gear'?'gear:'+slot.value:group;
    }
    function coveredScope(){return scope===scopeKey()||optionCount===null&&scope==='summary:all';}
    function nativeTerm(){
      const q=norm(search.value);
      if(q.length<2||typeof n.CMarket.idsFor!=='function')return '';
      const ids=n.CMarket.idsFor(q);
      if(!Array.isArray(ids)||!ids.length||ids.length>=300)return '';
      const matched=new Set(ids),words=q.split(' ');
      // The Companion also searches descriptions and aliases. Narrow the native
      // request only if it covers every local match for these terms.
      for(const row of index.values())if(words.every(w=>row.terms.includes(w))&&!matched.has(row.id))return '';
      return q;
    }
    function changeScope(){
      if(!['all','weapon','gear'].includes(group))optionCount=null;
      page=restorePage=0;
      if(live&&!coveredScope()){load(false);return;}
      draw();
    }
    function open(){
      if(draft()){n.game?.toast?.('กลับจากหน้าวางขายหรือของฉันก่อนเปิดค้นหาตามหมวด');return false;}
      if(shown&&owner===identity())return true;
      unwatchDetail();
      if(n.CMarket.state().sheet?.kind==='item')win.querySelector('button[data-cgo="unsheet"]')?.click();
      if(identity()!==owner){
        stop();owner=identity();previousShelf=null;scanSheet=null;offers=new Map();pieces=new Map();
        index=catalog(n);scope=serverTerm='';cursor=null;stamp=note='';visibleRows='';doneKeys=new Set();
        const p=preferences()||{};
        group=Object.hasOwn(categories,p.group)?p.group:'all';live=p.live===true;
        optionCount=live&&['gear','weapon','all'].includes(group)&&counts.has(p.optionCount)?p.optionCount:null;
        search.value=String(p.q||'').slice(0,120);sub.value=p.sub||'';slot.value=p.slot||'';order.value=p.order||'low';
        page=restorePage=Math.max(0,Number(p.page)|0);scroll=Number(p.scroll)||0;outerScroll=Number(p.outerScroll)||0;
        restoreViewport=live?{page,scroll,outerScroll}:null;
        resumeOnReturn=live;mayReuse=true;
      }
      if(!index.size)index=catalog(n);
      shown=true;win.classList.add('nc-mkt-open');win.classList.remove('folded');
      box.hidden=false;toggle.textContent='กลับหน้าตลาด';toggle.setAttribute('aria-expanded','true');
      remember=true;draw();grid.scrollTop=scroll;box.scrollTop=outerScroll;search.focus({preventScroll:true});
      if(resumeOnReturn&&live){resumeOnReturn=false;load(true);}
      return true;
    }
    function close(focus,openingItem=false){
      if(!shown)return;
      remember=!focus;resumeOnReturn=busy;saveView();
      if(busy)note='พักโหลดไว้ที่หน้าล่าสุด';
      closeScanSheet();
      stop();shown=false;box.hidden=true;win.classList.remove('nc-mkt-open');toggle.textContent='ค้นหาตามหมวด';
      toggle.setAttribute('aria-expanded','false');if(focus)toggle.focus();
      const previous=previousShelf;previousShelf=null;
      if(!previous||owner!==identity()||draft())return;
      const s=n.CMarket.state();
      // Filters and page belong to this window. Return them even when the user
      // closed it while reading. A closed window does not need another request.
      Object.assign(s,{f:previous.f,shelf:previous.shelf,page:previous.page,filters:previous.filters});
      mayReuse=false;
      if(openingItem||win.hidden||s.sheet)return;
      const revision=token;
      async function refreshPrevious(){
        const until=Date.now()+12000;
        const stillHere=()=>revision===token&&!shown&&!win.hidden&&owner===identity()&&!s.sheet&&s.f===previous.f&&s.shelf===previous.shelf&&s.page===previous.page;
        while(s.loading&&stillHere()&&Date.now()<until)await wait(120);
        if(stillHere()&&!s.loading)n.CMarket.shelf(previous.page);
      }
      refreshPrevious();
    }
    function switchMode(value){
      if(value===live&&(value||optionCount===null))return;
      if(!value){
        optionCount=null;
        if(busy){stop();note='หยุดโหลดก่อนครบทุกหน้า';}
      }
      live=value;page=restorePage=0;if(live&&(!coveredScope()||!stamp&&!busy||serverTerm&&serverTerm!==norm(search.value))){load(coveredScope()&&(!serverTerm||serverTerm===norm(search.value)));return;}draw();
    }
    async function readPieces(row,card,valid){
      await pace();
      if(!valid())return false;
      const trigger=win.querySelector('[data-ck="'+CSS.escape(row.key)+'"]');
      if(!trigger)return false;
      trigger.click();
      const sheet=n.CMarket.state().sheet;
      if(sheet?.key!==row.key)throw Error('เปิดประกาศของ '+row.name+' ไม่สำเร็จ');
      scanSheet=sheet;
      let seen=0;
      try{
        const complete=await listingPages(n,win,sheet,valid,list=>{
          for(const offer of list.slice(seen)){
            const copy=offer.copy;
            if(!copy||copy.lc||offer.id==null||!(offer.price>0))continue;
            if(copy.rows!=null&&!Array.isArray(copy.rows))continue;
            const rows=copy.rows||[];
            pieces.set(row.key+'/'+offer.id,{row,id:offer.id,price:offer.price,seller:offer.seller||'',count:rows.length,
              words:typeof n.rowText==='function'?rows.map(r=>n.rowText(r)).filter(Boolean).join(' · '):''});
          }
          seen=list.length;draw(true);
          return false;
        },pace);
        return complete&&(Number.isInteger(n.CMarket.state().sheetTotal)||!(card.n>seen));
      }finally{if(scanSheet===sheet)closeScanSheet();}
    }
    function load(resume=false){
      if(!shown||draft()||identity()!==owner){close(false);return;}
      if(!previousShelf){
        const s=n.CMarket.state();previousShelf={f:{...s.f},shelf:s.shelf,page:s.page,filters:s.filters};
      }
      const job=++token,category=group,gearSlot=group==='gear'?slot.value:'',detailed=optionCount!==null;
      const valid=()=>job===token&&shown&&identity()===owner&&!draft()&&n.SQ.isOpen('cmarket');
      const continuing=resume&&coveredScope()&&cursor!==null&&(!serverTerm||serverTerm===norm(search.value));
      const shelf=continuing&&scope==='summary:all'?'all':shelfForGroup();
      const reuse=mayReuse&&!scope;mayReuse=false;
      if(!continuing){
        cursor=0;doneKeys=new Set();stamp='';offers=new Map();pieces=new Map();
        serverTerm=nativeTerm();
        if(!resume)page=restorePage=0;
      }
      live=true;busy=true;if(!continuing)scope=scopeKey();note='กำลังอ่านประกาศจากตลาด';draw(true);
      worker=worker.then(async()=>{
        if(!valid())return;
        try{
          let incomplete=false;
          const result=await readShelves(n,win,valid,async(cards,num,pages)=>{
            listings(n,index,cards,offers);note='กำลังโหลดหน้า '+num+' / '+pages;draw(true);
            const words=norm(search.value).split(' ').filter(Boolean);
            const matches=card=>words.every(word=>index.get(card?.key)?.terms.includes(word));
            for(const card of detailed?[...cards].sort((a,b)=>Number(matches(b))-Number(matches(a))):[]){
              if(!valid())return;
              const row=index.get(card?.key);
              if(!row||doneKeys.has(row.key)||!['gear','weapon'].includes(row.group))continue;
              if((category!=='all'&&row.group!==category)||(gearSlot&&row.slot!==gearSlot))continue;
              const complete=await readPieces(row,card,valid);
              if(!valid())return;
              if(complete)doneKeys.add(row.key);else incomplete=true;
            }
            if(valid())cursor=num;
          },shelf,{startPage:cursor,reuse,term:serverTerm,pace});
          if(job!==token)return;
          cursor=null;stamp=new Date().toLocaleTimeString('th-TH',{hour:'2-digit',minute:'2-digit'});
          note=(incomplete?'อ่านประกาศได้บางส่วน · ':'')+(result.changed||offers.size!==result.total?'รายการเปลี่ยนระหว่างโหลด · ':'')+'อัปเดต '+stamp+' น.';
        }catch(e){
          if(job===token)note=e.message+' · ผลที่โหลดได้ '+amount(detailed?pieces.size:offers.size)+' รายการ';
        }finally{if(job===token){busy=false;draw(true);}}
      });
    }
    function icon(row){
      const slot=node('span','','nc-mkt-icon');
      try{
        if(row.kind==='item'&&n.itemIcon){
          const cv=document.createElement('canvas');cv.width=cv.height=40;
          cv.getContext('2d').drawImage(n.itemIcon(row.id,64),0,0,40,40);slot.append(cv);
        }else{
          const src=row.kind==='pot'?n.ASSET_MANIFEST?.[row.icon]?.src:n.matIcon?.(row.id);
          if(src){const img=new Image();img.loading='lazy';img.alt='';img.src=src;slot.append(img);}
        }
      }catch(e){/* An unloaded icon does not hide its item. */}
      return slot;
    }
    async function showItem(row,piece){
      if(identity()!==owner||!n.SQ.isOpen('cmarket')||!index.has(row.key)){close(false);return;}
      if(draft()){message('ปิดหน้าวางขายก่อนเลือกสินค้า');return;}
      if(openingDetail)return;
      const wasLoading=busy;
      if(scanSheet||n.CMarket.state().loading){
        // The native market matches replies in send order. Drain only the current
        // read before opening this item, even when other shelf pages remain.
        openingDetail=true;stop();const intent=token;message('กำลังเปิด '+row.name);
        try{
          await worker;
          const end=Date.now()+12000;
          while(n.CMarket.state().loading&&intent===token&&shown&&owner===identity()&&!win.hidden){
            if(Date.now()>=end){note='ตลาดยังไม่ตอบ · กดสินค้าอีกครั้งได้';draw(true);return;}
            await nextMarketUpdate(win);
          }
        }finally{openingDetail=false;}
        if(intent!==token||!shown||owner!==identity()||draft()||!n.SQ.isOpen('cmarket'))return;
      }
      close(false,true);
      resumeOnReturn=wasLoading;
      const card=win.querySelector('[data-ck="'+CSS.escape(row.key)+'"]');
      if(card)card.click();else n.CMarket.view(row.key);
      const sheet=n.CMarket.state().sheet,revision=token;
      if(sheet?.kind!=='item'||sheet.key!==row.key){open();return;}
      returnSheet=sheet;toggle.textContent='กลับผลค้นหา';
      detailObserver=new MutationObserver(check);
      detailObserver.observe(win.querySelector('[data-f="main"]')||win,{childList:true});
      if(!piece)return;
      const valid=()=>token===revision&&!shown&&identity()===owner&&n.CMarket.state().sheet===sheet;
      let found=false;
      try{
        await listingPages(n,win,sheet,valid,list=>{
          const i=list.findIndex(l=>l.id===piece.id);
          if(i<0)return false;
          const el=win.querySelector('[data-co="'+i+'"]');
          if(el){el.scrollIntoView({block:'nearest'});el.click();found=true;}
          return true;
        },pace);
      }catch(e){if(valid())n.game?.toast?.(e.message);return;}
      if(!found&&valid())n.game?.toast?.('ไม่พบประกาศเดิมแล้ว · ลองโหลดผลใหม่');
    }
    function draw(keepScroll=false){
      if(!shown)return;
      if(identity()!==owner){close(false);return;}
      const top=keepScroll?grid.scrollTop:0;
      sub.hidden=group!=='material'||!n.CMarket.matGroup;
      slot.hidden=group!=='gear';
      options.hidden=!['all','weapon','gear'].includes(group);
      for(const [num,b] of counts)b.setAttribute('aria-pressed',String(num===optionCount));
      const detailed=optionCount!==null,words=norm(search.value).split(' ').filter(Boolean);
      let results;
      if(detailed){
        results=Array.from(pieces.values()).filter(p=>p.count===optionCount&&
          (group==='all'||p.row.group===group)&&(slot.hidden||!slot.value||p.row.slot===slot.value)&&
          words.every(w=>p.row.terms.includes(w)));
        results.sort((a,b)=>(order.value==='name'?0:order.value==='high'?b.price-a.price:a.price-b.price)||
          collator.compare(a.row.name,b.row.name)||collator.compare(String(a.id),String(b.id)));
      }else{
        results=find(index,offers,group,search.value,live,order.value,sub.hidden?'':sub.value)
          .filter(row=>slot.hidden||!slot.value||row.slot===slot.value);
      }
      const pages=Math.max(1,Math.ceil(results.length/size));
      if(restorePage>0){
        page=restorePage;
        if(restorePage<pages||(!live||stamp))restorePage=0;
      }
      page=Math.max(0,Math.min(pages-1,page));prev.disabled=page===0;next.disabled=page+1>=pages;
      order.hidden=!live;all.setAttribute('aria-pressed',String(!live));sale.setAttribute('aria-pressed',String(live));
      reload.textContent=busy?'หยุดโหลด':cursor!==null?'โหลดต่อ':'โหลดประกาศทุกหน้า';reload.hidden=!live;
      for(const [id,b] of chips)b.setAttribute('aria-pressed',String(id===group));
      message((detailed?'พบประกาศ '+optionCount+' ออปชั่น ':live?'พบสินค้าวางขาย ':'พบไอเท็ม ')+amount(results.length)+' รายการ'+(live&&note?' · '+note:''));
      nav.hidden=pages<2;label.textContent='หน้า '+amount(page+1)+' / '+amount(pages);
      const visible=results.slice(page*size,(page+1)*size);
      const empty=busy?'กำลังค้นจากชั้นตลาด…':live&&!stamp?'ยังยืนยันประกาศทุกหน้าไม่ได้':live?'ยังไม่พบประกาศที่ตรงกัน':'ไม่พบไอเท็มที่ตรงกับคำค้น';
      const signature=JSON.stringify([live,detailed,visible.length?'':empty,visible.map(hit=>detailed?
        [hit.row.key,hit.id,hit.price,hit.count,hit.seller,hit.words]:[hit.key,live?offers.get(hit.key):null])]);
      if(signature===visibleRows){if(!keepScroll)grid.scrollTop=0;return;}
      visibleRows=signature;
      const rows=document.createDocumentFragment();
      for(const hit of visible){
        const row=detailed?hit.row:hit;
        const b=button('',()=>showItem(row,detailed?hit:null));b.className='ghost nc-mkt-item';b.title='ดูประกาศขาย '+row.name+' · '+row.id;
        const col=node('span'),name=node('strong',row.name),offer=offers.get(row.key);
        const terms=[categories[row.group],row.detail].filter((value,i,a)=>value&&a.indexOf(value)===i);
        col.append(name,node('small',terms.join(' · ')));
        if(detailed){
          col.append(node('b',amount(hit.price)+' เหรียญ/ชิ้น','nc-mkt-price'),node('small',hit.count+' ออปชั่น'+(hit.seller?' · '+hit.seller:'')));
          if(hit.words)col.append(node('small',hit.words));
        }else if(live&&offer){
          const price=node('b',amount(offer.price)+' เหรียญ/ชิ้น','nc-mkt-price');
          col.append(price,node('small',[Number.isFinite(offer.sellers)?amount(offer.sellers)+' ร้าน':'',Number.isFinite(offer.n)?amount(offer.n)+' ชิ้น':''].filter(Boolean).join(' · ')));
        }
        b.append(icon(row),col);rows.append(b);
      }
      if(!results.length)rows.append(node('p',empty,'nc-mkt-empty'));
      grid.replaceChildren(rows);grid.scrollTop=top;
      if(restoreViewport&&visible.length&&page===restoreViewport.page){
        grid.scrollTop=restoreViewport.scroll;box.scrollTop=restoreViewport.outerScroll;restoreViewport=null;
      }
    }
    search.addEventListener('input',()=>{
      page=restorePage=0;clearTimeout(typing);draw();
      if(live&&(serverTerm||busy))typing=setTimeout(()=>{
        if(shown&&live&&identity()===owner&&nativeTerm()!==serverTerm)load(false);
      },240);
    });
    order.onchange=()=>{page=restorePage=0;draw();};
    grid.addEventListener('scroll',()=>{if(shown&&!win.hidden)scroll=grid.scrollTop;});
    box.addEventListener('scroll',()=>{if(shown&&!win.hidden)outerScroll=box.scrollTop;});
    for(const type of ['pointerdown','input','change','wheel','keydown'])box.addEventListener(type,()=>{restoreViewport=null;},{passive:true});
    for(const type of ['click','input','change'])box.addEventListener(type,e=>e.stopPropagation());
    box.addEventListener('keydown',e=>{if(e.key==='Escape'){e.preventDefault();close(true);}e.stopPropagation();});
    function check(){
      if(shown&&identity()!==owner){close(false);unwatchDetail();return;}
      if(win.hidden){
        windowWasHidden=true;
        if(shown)close(false);
        unwatchDetail();
        if(!idleCleanup&&index.size)idleCleanup=setTimeout(()=>{
          idleCleanup=0;
          if(!win.hidden||shown)return;
          restorePage=Math.max(restorePage,page);
          if(live)restoreViewport={page:restorePage,scroll,outerScroll};
          index.clear();offers.clear();pieces.clear();doneKeys.clear();
          visibleRows=scope=serverTerm=stamp=note='';cursor=null;resumeOnReturn=live;
          grid.replaceChildren();
        },120000);
        return;
      }
      clearTimeout(idleCleanup);idleCleanup=0;
      if(returnSheet&&identity()!==owner){unwatchDetail();return;}
      const sheet=n.CMarket.state().sheet;
      if(returnSheet&&sheet&&sheet!==returnSheet)unwatchDetail();
      if(!shown&&!sheet&&(returnSheet||windowWasHidden&&(owner===identity()?remember:preferences()?.remember)))open();
      windowWasHidden=false;
    }
    windowWasHidden=true;
    new MutationObserver(check).observe(win,{attributes:true,attributeFilter:['hidden']});
    window.addEventListener('pagehide',()=>{if(shown)saveView();});
    return {open,close,check,
      lastOffer(key){return owner===identity()?offers.get(key):null;},
      viewKey(key){
        if(!shown||owner!==identity()||!index.has(key))return false;
        showItem(index.get(key),null);return true;
      }
    };
  }
  const bindings=new WeakMap();
  function attach(n){
    if(!n?.SQ?.isOpen?.('cmarket')||!n.SQ.el||!n.SQ.css||!n.CMarket?.view||!n.CMarket?.state)return null;
    const win=n.SQ.el('cmarket');if(!win?.querySelector('.tb'))return null;
    if(!bindings.has(win))bindings.set(win,create(n,win));
    const binding=bindings.get(win);binding.check();return binding;
  }
  function open(n){
    if(!n?.game?.player||!n.CMarket?.open||!n.SQ||n.SQ.on&&!n.SQ.on())throw Error('รอให้เกมเปิดใช้งานตลาดกลาง');
    if(!n.SQ.isOpen('cmarket'))n.CMarket.open();
    const view=attach(n);
    if(!view||!view.open())throw Error('เปิดหน้าค้นหาไม่ได้ · กลับหน้าชั้นสินค้าในตลาดก่อน');
    return true;
  }
  // Observe only the three container edges that open a market window. The game
  // redraws its shelf frequently; those descendants need no observers.
  function watch(){
    let board=null, win=null, windows=null, visibility=null;
    function bindWindow(){
      const next=board?.querySelector(':scope > [data-sq="cmarket"]')||null;
      if(next===win)return;
      visibility?.disconnect();win=next;
      if(!win)return;
      const entered=()=>{if(!win.hidden)attach(root.NC);};
      visibility=new MutationObserver(entered);
      visibility.observe(win,{attributes:true,attributeFilter:['hidden']});
      entered();
    }
    function bindBoard(){
      const next=document.getElementById('sq');
      if(next===board)return;
      windows?.disconnect();board=next;bindWindow();
      if(!board)return;
      windows=new MutationObserver(bindWindow);windows.observe(board,{childList:true});
    }
    new MutationObserver(bindBoard).observe(document.body,{childList:true});bindBoard();
  }
  function lastOffer(n,key){const win=n.SQ?.el?.('cmarket');return win?bindings.get(win)?.lastOffer(key):null;}
  function viewKey(n,key){
    const market=n.CMarket;
    if(!market?.view)return false;
    if(n.SQ?.isOpen?.('cmarket')&&['sell','mine'].includes(market.state()?.sheet?.kind))return false;
    if(!attach(n)?.viewKey(key))market.view(key);
    return true;
  }
  const api={attach,open,catalog,find,listings,readShelves,lastOffer,viewKey};
  if(typeof module!=='undefined'&&module.exports)module.exports=api;
  else if(!root.NightcampMarketSearch){
    root.NightcampMarketSearch=api;
    if(document.body)watch();else document.addEventListener('DOMContentLoaded',watch,{once:true});
  }
})(globalThis);
