'use strict';
function showTab(sid,resetHome=false){
  active=sid;
  $('tabs').hidden=sessions.size===0;
  $('home').hidden=!!sid; $('terminals').hidden=!sid;
  $('homeTab').classList.toggle('selected',!sid);
  for(const [id,s] of sessions){
    s.pane.hidden=id!==sid;
    s.tab.classList.toggle('selected',id===sid);
    if(id===sid){
      s.tab.scrollIntoView({block:'nearest',inline:'nearest'});
      requestAnimationFrame(()=>{if(sessions.get(active)===s){s.fit.fit(); s.term.focus();}});
    }
  }
  if(!sid){
    if(resetHome) startPage();
    else render();
  }
}
$('homeTab').onclick=()=>showTab('');
$('plusTab').onclick=()=>showTab('',true);
function status(s,value,description){
  s.tab.dataset.status=s.status=value;
  s.label.textContent=description;
  s.reconnect.hidden=value!=='end';
  s.paste.disabled=value!=='ready';
  if(!active) render();
}
async function connect(p){
  if(!p.hasPassword){
    const secret=el('input'); secret.type='password'; secret.autocomplete='new-password'; secret.required=true; secret.maxLength=4096;
    const label=el('label','','Пароль'); label.append(secret);
    const ok=await ask('Вход по SSH',[para(p.login+'@'+endpoint(p)),label,para('Пароль будет использован только для этого сеанса.')],'Подключиться',false,secret);
    const password=secret.value; secret.value='';
    if(ok) launch(p,password);
  } else launch(p);
}
function removeTab(sid){
  const s=sessions.get(sid); if(!s)return;
  send('close',{sid}); sessions.delete(sid);
  s.term.dispose(); s.tab.remove(); s.pane.remove();
  showTab(active===sid?[...sessions.keys()].at(-1)||'':active);
}
async function closeTab(sid){
  const s=sessions.get(sid); if(!s) return;
  if(s.status==='ready'&&!await ask('Завершить сеанс?', [para(s.p.login+'@'+endpoint(s.p))],'Завершить',true))return;
  removeTab(sid);
}
function launch(p,password=''){
  const sid=crypto.randomUUID();
  const tab=el('div','tab');
  const label=button(p.name,'',()=>showTab(sid));
  label.replaceChildren(el('i','live'),el('span','',p.name));
  label.title=p.login+'@'+endpoint(p);
  tab.append(label,button('Закрыть сеанс','',()=>closeTab(sid),'close')); $('tabList').append(tab);
  const pane=el('div','session'),bar=el('div','bar'),screen=el('div','terminal');
  const reconnect=button('Повторить','',()=>{
    const fresh=p.id?get(p.id):p;
    removeTab(sid);
    if(fresh) connect(fresh); else toast('Подключение удалено.');
  });
  const state=el('small');
  const copy=button('Копировать','',()=>{
    if(term.hasSelection()) send('copy',{sid,text:term.getSelection()}); else toast('Выделите текст в терминале.');
  });
  const paste=button('Вставить','',()=>send('paste',{sid}));
  bar.append(el('strong','',label.title),state,reconnect,copy,paste);
  pane.append(bar,screen); $('terminals').append(pane);
  const term=new Terminal({cursorBlink:true,fontFamily:'Consolas, monospace',fontSize:16,
    scrollback:6000, theme:{background:'#0d1020',foreground:'#e8edf8',cursor:'#fff',selectionBackground:'#435496'}});
  const fit=new FitAddon.FitAddon(); term.loadAddon(fit);
  const s={sid,p,tab,pane,term,fit,label:state,reconnect,paste};
  sessions.set(sid,s); status(s,'starting','Подключение…'); showTab(sid); term.open(screen); fit.fit(); term.focus();
  term.attachCustomKeyEventHandler(e=>{
    if(e.ctrlKey&&e.shiftKey&&['KeyC','KeyV','KeyW'].includes(e.code)){
      if(e.type==='keydown'){
        e.preventDefault();
        if(e.code==='KeyC')copy.click();
        if(e.code==='KeyV')paste.click();
      }
      return false;
    }
    return !(e.ctrlKey && e.code==='Tab');
  });
  term.onData(text=>{
    if(s.status==='ready') send('input',{sid,text});
  });
  term.onResize(({cols,rows})=>{if(s.status==='ready')send('resize',{sid,cols,rows});});
  send('connect',{...(p.id?{id:p.id}:p),sid,password,cols:term.cols,rows:term.rows});
}
window.addEventListener('resize',()=>sessions.get(active)?.fit.fit());
async function verifyKey(d,s){
  const parts=[para(d.endpoint+' · '+d.algorithm)];
  if(d.known){
    parts.push(para('Соединение остановлено до передачи пароля. Проверьте замену ключа у администратора.'),para('Сохранённый ключ'),el('code','',d.known),para('Полученный ключ'),el('code','',d.digest));
    s.changed=true;
    await ask('Ключ сервера изменился',parts,'Закрыть',false,null,null);
    return;
  }
  parts.push(para('Сверьте отпечаток ключа с администратором сервера, прежде чем передавать пароль.'),el('code','',d.digest));
  const allow=await ask('Доверять серверу?',parts,'Доверять и подключиться',false,$('reject'),'Отмена',()=>{
    if(s.status==='end'||!sessions.has(d.sid)) modal.close('no');
    else modal.dataset.session=d.sid;
  });
  delete modal.dataset.session;
  if(s.status!=='end'&&sessions.has(d.sid))send('trust',{sid:d.sid,allow});
}
async function received({data:d}){
  if(d.type==='state'){
    profiles=d.state.profiles;
    document.body.dataset.theme=d.state.theme;
    if(mode==='loading'||d.saved||d.note) startPage();
    else render();
    $('home').inert=false;
    if(d.note)toast(d.note);
    if(d.connect&&get(d.saved)) connect(get(d.saved));
    return;
  }
  if(d.type==='keys')return showKeys(d.keys);
  if(d.type==='error')return toast(d.message);
  const s=sessions.get(d.sid);
  if(!s)return;
  switch(d.type){
    case 'verify':return verifyKey(d,s);
    case 'ready':
      status(s,'ready','Подключено');
      send('resize',{sid:d.sid,cols:s.term.cols,rows:s.term.rows}); if(active===d.sid)s.term.focus();break;
    case 'data':
      s.term.write(Uint8Array.from(atob(d.chunk),c=>c.charCodeAt(0)),()=>send('ack',{sid:d.sid}));break;
    case 'paste':
      if((!/\r|\n/.test(d.text)||await ask('Вставить несколько строк?',[para('В терминале они могут быть выполнены сразу после вставки.')],'Вставить',true))&&active===d.sid&&s.status==='ready'){
        s.term.paste(d.text);
      }
      s.term.focus(); break;
    case 'end':
      if(modal.dataset.session===d.sid) modal.close('no');
      status(s,'end',s.changed?'Ключ сервера изменился.':d.message); break;
  }
}
document.addEventListener('keydown',e=>{
  if(modal.open||mode==='loading') return;
  const ctrl=e.ctrlKey&&!e.altKey;
  if(ctrl&&e.code==='Tab'){
    const all=['',...sessions.keys()];
    showTab(all[(all.indexOf(active)+(e.shiftKey?-1:1)+all.length)%all.length]);
  }else if(active){
    if(ctrl&&e.shiftKey&&e.code==='KeyW')closeTab(active);else return;
  }else if(e.key==='Escape'){
    if(mode!=='list') overview(); else {search.value=''; render();}
  }else if(ctrl&&e.code==='KeyN') goNew(false);
  else if(ctrl&&e.code==='KeyT') goNew(true);
  else if(ctrl&&e.code==='KeyF'&&profiles.length){overview();search.focus();search.select();}
  else if(e.key==='F1')$('help').click();
  else return;
  e.preventDefault();
},true);
window.chrome.webview.addEventListener('message',received);
send('load');
