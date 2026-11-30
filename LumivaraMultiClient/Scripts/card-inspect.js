/* Read-only Ctrl+click inspection of the inventory's actual entry. */
(() => {
  'use strict';
  if(document.getElementById('nc-card-look-style'))return;
  const css=document.createElement('style');
  css.id='nc-card-look-style';
  css.textContent=`
    #nc-card-look{position:fixed;z-index:2147483646;box-sizing:border-box;width:320px;max-width:calc(100vw - 16px);max-height:calc(100vh - 16px);overflow:auto;overscroll-behavior:contain;border:1px solid #354e80;border-radius:5px;background:#fff;color:#20304f;box-shadow:0 4px 18px #11214355;font:14px/1.5 "Leelawadee UI",Tahoma,sans-serif;text-align:left;pointer-events:auto}
    #nc-card-look *{box-sizing:border-box}
    #nc-card-look [hidden]{display:none!important}
    #nc-card-look header{display:flex;align-items:center;gap:8px;padding:8px 10px;background:#243f83;color:white}
    #nc-card-look header :is(img,canvas){width:34px;height:34px;object-fit:contain;background:#eff3ff;border-radius:3px}
    #nc-card-look strong{flex:1;overflow-wrap:anywhere}
    #nc-card-look section{padding:8px 11px;border-top:1px solid #d6dfee}
    #nc-card-look h3,#nc-card-look p{margin:0;font:inherit}
    #nc-card-look h3{font-size:12px;font-weight:700;color:#435b80}
    #nc-card-look p+p{margin-top:3px}
    #nc-card-look .meta{font-size:12px;color:#52627c}
    #nc-card-look .prices{background:#f3f6fc}
    #nc-card-look button{cursor:pointer;border:1px solid #91a6c9;border-radius:4px;background:white;color:#193b76;padding:3px 8px;font:inherit}
    #nc-card-look header button{font-weight:bold;line-height:1.2;min-height:25px}
    #nc-card-look footer{display:flex;gap:6px;flex-wrap:wrap;padding:0 11px 9px;background:#f3f6fc}
    #nc-card-look button:focus-visible{outline:2px solid #4783db;outline-offset:1px}
  `;
  document.head.append(css);
  const el=(tag,text,cls)=>{
    const node=document.createElement(tag);
    if(text)node.textContent=text;
    if(cls)node.className=cls;
    return node;
  };
  const money=x=>Number.isSafeInteger(x)&&x>0;
  const coins=x=>x.toLocaleString('th-TH')+' เหรียญ';
  const identity=n=>n.OnlineWorld?.me??n.game?.player;
  let current=null,cacheOwner=null,queryBusy=false,nextQuery=null;
  const prices=new Map();
  function tradePrice(n,key){
    const owner=identity(n);
    if(owner!==cacheOwner){prices.clear();cacheOwner=owner;}
    if(!n.Online?.rpc||n.Online.enabled===false||n.OnlineWorld?.ready===false)
      return Promise.reject(Error('รอเชื่อมต่อตลาด'));
    const old=prices.get(key);
    if(old&&Date.now()-old.at<60000)return old.value;
    const record={at:Date.now()};
    record.value=new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>reject(Error('ตลาดยังไม่ตอบ')),8000);
      Promise.resolve().then(()=>n.Online.rpc('nc_market',{op:'prices',keys:[key]}))
        .then(result=>{
          if(!Array.isArray(result?.prices))throw Error('ยังไม่ได้รับข้อมูลราคา');
          const row=result.prices.find(x=>x?.key===key);
          resolve({row,days:Number.isInteger(result.days)&&result.days>0?result.days:7});
        }).catch(()=>reject(Error('อ่านราคาจากตลาดไม่ได้'))).finally(()=>clearTimeout(timer));
    }).catch(error=>{if(prices.get(key)===record)prices.delete(key);throw error;});
    prices.set(key,record);
    if(prices.size>64)prices.delete(prices.keys().next().value);
    return record.value;
  }
  function bagEntry(n,key,p){
    const split=key.indexOf(':'),prefix=key.slice(0,split),id=key.slice(split+1);
    if(prefix==='m'||prefix==='mb'){
      const M=n.MATERIALS?.[id];
      if(M)return {kind:'mat',id,M,name:M.name,bound:prefix==='mb'||!!M.bound};
    }
    if(prefix==='i'||prefix==='s'){
      const it=n.ITEMS?.[id];
      if(it)return {kind:prefix==='i'?'item':'store',id,it,name:it.name};
    }
    if((prefix==='c'||prefix==='z')&&/^\d+$/.test(id)){
      const gear=n.GEAR,bag=prefix==='c'?gear?.bag?.(p):gear?.store?.(p);
      if(Array.isArray(bag)){
        const uid=Number(id),copy=bag.find(row=>row.u===uid),it=copy&&n.ITEMS?.[copy.id];
        if(!copy)return null;
        if(it)return {kind:prefix==='c'?'item':'store',id:copy.id,it,copy,name:it.name};
      }
    }
    // These three pouches use a piece number on the button, not a market ID.
    const piece=/^([rlq]):(\d+)$/.exec(key);
    if(!piece)return n.Inv?.entryOf?.(key,p);
    const uid=piece[2];
    if(prefix==='r'){
      const r=n.RunePouch?.byId(uid);
      if(!r)return null;
      return {kind:'rune',id:'bl_rune_'+r.kind+'_'+r.tier,r,name:n.RunePouch.name(r)};
    }
    const pet=prefix==='q',pouch=pet?n.PetPieces:n.LookPieces,v=pouch?.byU(uid);
    if(!v)return null;
    return {kind:pet?'petpiece':'lookpiece',v,id:v.id,name:pet?n.PETS?.[v.id]?.name:pouch.name(v)};
  }
  function marketKey(n,entry){
    const {kind,id}=entry;
    if(kind==='mat'||kind==='pot'||kind==='rune')return kind+':'+id;
    if(['item','store','lookpiece','petpiece'].includes(kind)){
      const item=entry.it||n.ITEMS?.[id];
      if(kind!=='petpiece'&&item?.slot==='glasses'&&n.MATERIALS?.['fc_'+id])return 'mat:fc_'+id;
      return 'item:'+id;
    }
    return null;
  }
  function inventoryCell(e){
    return e.target.closest?.('#sq [data-sq="bag"]:not([hidden]) .sl[data-k],#sq [data-sq="equip"]:not([hidden]) .sl[data-slot][data-k],#inv:not([hidden]) #iv-grid [data-k],#inv:not([hidden]) .iv-slot:not(.covered)[data-slot]');
  }
  function clickedItem(e){
    if(!e.ctrlKey||e.button!==0)return null;
    const cell=inventoryCell(e);
    const n=window.NC,p=n?.game?.player;
    if(!cell||!p)return null;
    let cellKey=cell.dataset.k;
    if(!cellKey&&cell.dataset.slot){
      const id=n.Inv?.slotItem?.(p,cell.dataset.slot);
      if(id)cellKey=n.Inv.cellKey?.(p,cell.dataset.slot,id);
    }
    if(!cellKey)return null;
    const entry=bagEntry(n,cellKey,p);
    if(!entry?.id||typeof entry.id!=='string')return null;
    return {cell,n,entry,key:marketKey(n,entry)};
  }
  function section(parent,title,cls){
    const s=el('section','',cls);s.append(el('h3',title));parent.append(s);return s;
  }
  function close(restoreFocus=false){
    if(!current)return;
    const {panel,cell,watch,observer,timer}=current;
    current=null;nextQuery=null;clearTimeout(timer);clearInterval(watch);observer.disconnect();panel.remove();
    if(restoreFocus&&cell.isConnected)cell.focus({preventScroll:true});
  }
  function position(){
    if(!current)return;
    const {panel,anchor,bag}=current, pad=8,b=bag.getBoundingClientRect(),w=panel.offsetWidth,h=panel.offsetHeight;
    const cap=(v,size,screen)=>Math.max(pad,Math.min(v,screen-size-pad));
    let left,top=anchor.top;
    if(b.right+2*pad+w<=innerWidth)left=b.right+pad;
    else if(b.left>=w+2*pad)left=b.left-pad-w;
    else if(b.bottom+2*pad+h<=innerHeight){left=anchor.left;top=b.bottom+pad;}
    else if(b.top>=h+2*pad){left=anchor.left;top=b.top-pad-h;}
    else left=anchor.right+2*pad+w<=innerWidth?anchor.right+pad:anchor.left-w-pad;
    panel.style.left=cap(left,w,innerWidth)+'px';
    panel.style.top=cap(top,h,innerHeight)+'px';
  }
  function describeArt(parent,n,art,species){
    const active=section(parent,'ความสามารถ');
    if(art?.n)active.append(el('b',art.n));
    if(art.d)active.append(el('p',art.d));
    const element=art.el&&n.BL.ELTH?.(art.el);
    const meta=[element?'ธาตุ'+element:'',Number.isFinite(art.cd)?'คูลดาวน์พื้นฐาน '+art.cd+' วินาที':''].filter(Boolean);
    if(meta.length)active.append(el('p',meta.join(' · '),'meta'));
    const words=n.BL.arts.apWords?.(species);
    const lines=Array.isArray(words)?words.map(parts=>Array.isArray(parts)?parts.join(' · '):parts).filter(s=>typeof s==='string'&&s):[];
    if(lines.length){
      const passive=section(parent,'พาสซีฟเมื่อใส่ในช่องพาสซีฟ');
      for(const line of lines)passive.append(el('p',line));
    }
  }
  function describe(parent,n,en){
    const {kind,id}=en,arts=n.BL?.arts;
    const species=kind==='mat'&&arts?.isCard?.(id)?arts.cardOf?.(id):null;
    const art=species&&arts.artOf?.(species);
    if(art)describeArt(parent,n,art,species);
    else{
      const def=kind==='pot'?(en.Q||n.POT?.DEF?.[id]):kind==='mat'||kind==='rune'?(en.M||n.MATERIALS?.[id]):
        kind==='petpiece'?n.PETS?.[id]:(en.it||n.ITEMS?.[id]);
      const lines=[];
      if(typeof def?.desc==='string'&&def.desc)lines.push(def.desc);
      if(kind==='rune')lines.push(n.RunePouch?.words(en.r));
      if(kind==='lookpiece')lines.push(...(n.LookPieces.rowsText(en.v)||[]));
      if(kind==='petpiece')lines.push(...(n.PetPieces.rowsText(en.v.po)||[]));
      if(en.copy?.rows&&n.rowText)lines.push(...en.copy.rows.map(row=>n.rowText(row)));
      if(kind==='tool'&&Number.isInteger(en.tier))lines.push('เครื่องมืออาชีพ · ขั้น '+en.tier);
      const texts=[...new Set(lines.filter(line=>typeof line==='string'&&line.trim()))];
      if(texts.length){const details=section(parent,'รายละเอียด');for(const text of texts)details.append(el('p',text));}
    }
    const marks=!en.copy&&(kind==='item'||kind==='store')
      ? {bound:n.isBound?.(id)||n.isKitPiece?.(id)||n.isHeroBound?.(id)}
      : n.SQ?.marksOf?.(n.game.player,en);
    if(marks?.bound||en.bound||en.v?.lk||en.M?.bound)parent.append(el('section','ชิ้นนี้ผูกตัวละคร','meta'));
    else if(marks?.kit)parent.append(el('section','อุปกรณ์แจกประจำตัว','meta'));
  }
  function addIcon(header,cell,entry,n){
    const icon=cell.querySelector('canvas.i,img.i,canvas[data-icon]')||cell.querySelector('img,canvas');
    if(icon?.tagName==='CANVAS'){
      const cv=el('canvas');cv.width=cv.height=40;
      if(icon.width&&icon.height)cv.getContext('2d').drawImage(icon,0,0,40,40);
      header.append(cv);return;
    }
    const src=icon?.currentSrc||icon?.getAttribute('src')||entry.img||(entry.kind==='mat'&&n.matIcon?.(entry.id));
    if(src){const img=el('img');img.alt='';img.src=src;header.append(img);}
  }
  function marketSnapshot(n,key){
    let ask=null,history=null;
    if(n.SQ?.isOpen?.('cmarket')){
      const s=n.CMarket?.state?.(),sameSheet=s?.sheet?.key===key,first=sameSheet&&s.list?.[0];
      if(first&&first.k+':'+first.itemId===key&&money(first.price))ask=first.price;
      const win=n.SQ.el?.('cmarket');
      const label=win?.querySelector('.cm-card[data-ck="'+CSS.escape(key)+'"] .cm-cp');
      const amount=label?.textContent?.match(/^\s*([\d,]+)\s*\/ชิ้น\s*$/);
      if(!ask&&amount){const price=Number(amount[1].replaceAll(',',''));if(money(price))ask=price;}
      if(sameSheet||label){
        const row=s?.med?.[key];
        if(row?.key===key&&money(row.median))history=row;
      }
    }
    if(!ask){
      const offer=window.NightcampMarketSearch?.lastOffer?.(n,key);
      if(offer&&Date.now()-offer.at<60000&&money(offer.price))ask=offer.price;
    }
    return {ask,history};
  }
  function show(info){
    close();
    const {cell,n,entry,key}=info,owner=identity(n);
    const bag=cell.closest('[data-sq="bag"],[data-sq="equip"],#inv');
    const name=(entry.copy&&n.copyName?.(entry.copy))||entry.name||entry.id;
    const panel=el('aside');panel.id='nc-card-look';panel.setAttribute('role','dialog');panel.setAttribute('aria-label',name);
    const header=el('header');addIcon(header,cell,entry,n);
    const dismiss=el('button','×');dismiss.type='button';dismiss.setAttribute('aria-label','ปิดรายละเอียดไอเท็ม');
    dismiss.onclick=()=>close(true);header.append(el('strong',name),dismiss);panel.append(header);
    describe(panel,n,entry);
    const market=section(panel,'ตลาดกลาง · ราคาต่อชิ้น','prices');
    const quote=el('p','กำลังอ่านราคาซื้อขายจริง…');quote.setAttribute('role','status');
    const range=el('p','','meta');market.append(quote,range);
    if(['item','store','rune','lookpiece','petpiece'].includes(entry.kind)&&key)
      market.append(el('p','ราคาอ้างอิงรวมทุกออปชั่นของชนิดนี้','meta'));
    const {ask,history}=key?marketSnapshot(n,key):{};
    if(ask)market.append(el('p','ตั้งขายต่ำสุดที่เห็นล่าสุด '+coins(ask)));
    const footer=el('footer'),view=el('button','ดูประกาศขายปัจจุบัน'),retry=el('button','ลองอ่านราคาอีกครั้ง');
    view.type=retry.type='button';retry.hidden=true;footer.append(view,retry);panel.append(footer);
    view.onclick=()=>{
      if(window.NightcampMarketSearch?.viewKey?.(n,key))close();
      else range.textContent='กลับจากหน้าวางขายหรือรอตลาดพร้อม แล้วกดดูประกาศอีกครั้ง';
    };
    function valid(){return current?.panel===panel&&identity(n)===owner;}
    async function refresh(){
      if(!valid())return;
      if(queryBusy){nextQuery=refresh;return;}
      queryBusy=true;
      retry.hidden=true;quote.textContent='กำลังอ่านราคาซื้อขายจริง…';range.textContent='';
      try{
        const {row,days}=await tradePrice(n,key);
        if(!valid())return;
        renderPrice(row,days,false);
      }catch(error){
        if(!valid())return;
        quote.textContent=error.message;retry.hidden=false;
      }finally{
        queryBusy=false;
        const next=nextQuery;nextQuery=null;
        if(next)next();
      }
      if(valid())position();
    }
    function renderPrice(row,days,fromGame){
      if(money(row?.median)){
        quote.textContent='ราคากลาง '+days+' วัน  '+coins(row.median)+(fromGame?' · จากหน้าตลาดในเกม':'');
        if(money(row.low)&&money(row.high)&&row.high>=row.low)
          range.textContent='ซื้อขายจริง '+(row.low===row.high?coins(row.low):row.low.toLocaleString('th-TH')+'–'+coins(row.high));
      }else quote.textContent='ไม่มีราคาซื้อขายอ้างอิงใน '+days+' วันที่ผ่านมา';
    }
    const observer=new MutationObserver(()=>{if(valid()&&bag.hidden)close();});
    observer.observe(bag,{attributes:true,attributeFilter:['hidden']});
    const watch=setInterval(()=>{if(!bag.isConnected||bag.hidden||identity(n)!==owner||window.NC!==n)close();},500);
    current={panel,cell,bag,anchor:cell.getBoundingClientRect(),watch,observer};
    for(const type of ['click','dblclick','pointerdown','pointerup','mousedown','mouseup','wheel','keydown','keyup'])
      panel.addEventListener(type,e=>e.stopPropagation());
    retry.onclick=refresh;
    if(!key){
      quote.textContent=entry.kind==='tool'?'เครื่องมืออาชีพนี้ไม่มีรายการให้เทียบราคาในตลาดกลาง':'ไม่มีรายการตลาดกลางสำหรับไอเท็มนี้';
      footer.hidden=true;
    }
    if(history)renderPrice(history,7,true);
    document.body.append(panel);position();dismiss.focus({preventScroll:true});
    if(key&&!history)current.timer=setTimeout(refresh,90);
  }
  document.addEventListener('mouseover',e=>{
    if(e.ctrlKey&&inventoryCell(e))e.stopImmediatePropagation();
  },true);
  document.addEventListener('click',e=>{
    if(e.ctrlKey&&e.detail>1&&current&&current.cell===inventoryCell(e)){
      e.preventDefault();e.stopImmediatePropagation();return;
    }
    const item=clickedItem(e);
    if(!item)return;
    e.preventDefault();e.stopImmediatePropagation();show(item);
  },true);
  document.addEventListener('dblclick',e=>{
    if(e.ctrlKey&&e.button===0&&current&&current.cell===inventoryCell(e)){e.preventDefault();e.stopImmediatePropagation();}
  },true);
  document.addEventListener('pointerdown',e=>{
    if(current&&!current.panel.contains(e.target)&&!(e.ctrlKey&&current.cell===inventoryCell(e)))close();
  },true);
  window.addEventListener('keydown',e=>{
    if(current&&e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();close(true);}
  },true);
  window.addEventListener('resize',position);
  window.addEventListener('pagehide',()=>close());
})();
