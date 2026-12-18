'use strict';
const $ = id => document.getElementById(id);
const send = (type, fields = {}) => window.chrome.webview.postMessage({...fields, type});
const paths = {
  grid:'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
  plus:'M4 12h16M12 4v16', plusCircle:'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0 M7 12h10M12 7v10',
  terminal:'M2 4h20v16H2z M5.5 8l4 4-4 4M12 16h6',
  folder:'M2 18V5h7l2 2h11v11h-5M2 10h20M12 12v10m-4-4 4 4 4-4',
  palette:'M12 2C6 2 2 6 2 12s4 10 10 10c2 0 3-1 2-3s0-3 2-3h2c3 0 4-2 4-5 0-5-5-9-10-9z M6 13h.2M8 8h.2M13 6h.2M18 10h.2',
  help:'M7.5 8C7.5 2 17 2 17 8c0 3.5-5 3.5-5 7m0 3v2',
  key:'M13 13a5.6 5.6 0 1 0-2-2L3 19v3h4v-3h3v-3z M17 7h.1',
  lock:'M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0v3 M12 14v3',
  unlock:'M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0 M12 14v3',
  close:'m5 5 14 14M19 5 5 19', search:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0m-2 5 6 6',
  trash:'M3 6h18M9 6V3h6v3m-9 0 1 15h10l1-15m-8 4v7m4-7v7',
  edit:'M4 16 17 3l4 4-13 13-5 1zM14 6l4 4M4 16l4 4',
  star:'m12 2 3 6.5 7.2 1-5.3 5.2 1.3 7-6.2-3.4-6.3 3.4 1.3-7-5.2-5.2 7.2-1z',
};
function icon(name, fill=false) {
  const ns='http://www.w3.org/2000/svg', svg=document.createElementNS(ns,'svg'), path=document.createElementNS(ns,'path');
  svg.setAttribute('viewBox','0 0 24 24');
  svg.setAttribute('fill',fill?'currentColor':'none');
  svg.setAttribute('stroke','currentColor');
  svg.setAttribute('stroke-width',['terminal','folder','plusCircle','palette'].includes(name)?'1.35':'1.9');
  svg.setAttribute('aria-hidden','true');
  path.setAttribute('d',paths[name]);
  svg.append(path);
  if(name==='palette') for(const [x,y] of [[6,13],[8,8],[13,6],[18,10]]){
    const c=document.createElementNS(ns,'circle');
    c.setAttribute('cx',x); c.setAttribute('cy',y); c.setAttribute('r','0.62'); svg.append(c);
  }
  return svg;
}
document.querySelectorAll('[data-icon]').forEach(el=>el.append(icon(el.dataset.icon)));
function el(tag,css='',text=''){
  const node=document.createElement(tag); node.className=css; node.textContent=text; return node;
}
function button(label,css,fn,glyph){
  const b=el('button',css); b.type='button'; b.title=label; b.setAttribute('aria-label',label);
  b.append(glyph?icon(glyph):label); b.onclick=fn; return b;
}
let profiles=[], editing=null, mode='loading', color=0, locked=false, explicitlyUnlocked=false, active='', toastTimer;
const sessions=new Map(), editor=$('editor'), search=$('search');
const colors=['Синий','Бирюзовый','Фиолетовый','Оранжевый','Малиновый','Зелёный','Индиго','Красный'];
const fields=['name','group','host','port','login','password'];
const endpoint=p=>(p.host.includes(':')?'['+p.host+']':p.host)+':'+p.port;
const get=id=>profiles.find(p=>p.id===id);
function toast(message){
  clearTimeout(toastTimer);
  $('toast').hidden=false; $('toast').textContent=message;
  toastTimer=setTimeout(()=>$('toast').hidden=true,4200);
}
function pick(index){
  color=index;
  [...$('swatches').children].forEach((b,i)=>b.setAttribute('aria-pressed',String(i===index)));
}
colors.forEach((name,i)=>{
  const b=button(name,'swatch',()=>pick(i)); b.dataset.color=i; b.textContent=''; $('swatches').append(b);
});
function setLock(value){
  locked=value;
  for(const field of ['host','port','login','password']) $(field).readOnly=locked;
  $('lock').replaceChildren(icon(locked?'lock':'unlock'), locked?'Разблокировать':'Заблокировать');
  $('lock').setAttribute('aria-pressed',String(locked));
  $('lock').title=locked?'Разрешить изменение адреса, логина и пароля':'Защитить поля от случайного изменения';
  $('clearBox').hidden=locked||!editing?.hasPassword;
  $('clear').disabled=locked;
  $('password').disabled=$('clear').checked;
  $('password').placeholder=$('clear').checked?'Запросить при входе':editing?.hasPassword?(locked?'••••••••':'Оставить прежний пароль'):mode==='quick'?'Введите пароль':'Запросить при входе';
  $('lockHint').textContent=mode==='quick'?'Логин и пароль не сохранятся.':
    locked?'Адрес, логин и пароль защищены от изменений.':
    editing?.hasPassword?'Оставьте поле пароля пустым, чтобы сохранить прежний пароль.':
    'После сохранения поля будут заблокированы.';
}
$('clear').onchange=()=>{ $('password').value=''; setLock(false); };
$('lock').onclick=()=>{
  if(!locked && !editor.reportValidity()) return;
  if(locked) explicitlyUnlocked=true;
  setLock(!locked);
  if(!locked) $('login').focus();
};
function discard(){
  editor.reset(); $('password').value=''; editing=null; editor.hidden=true;
  $('new').removeAttribute('aria-pressed'); $('quick').removeAttribute('aria-pressed');
}
function edit(p=null,quick=false){
  discard(); editing=p; explicitlyUnlocked=false;
  mode=quick?'quick':p?'edit':'new';
  $('list').hidden=true; $('searchBox').hidden=true; editor.hidden=false;
  editor.classList.toggle('temporary',quick);
  if(!p) $(mode).setAttribute('aria-pressed','true');
  $('editorTitle').textContent=quick?'Быстрый вход':p?'Изменить подключение':'Новое подключение';
  $('delete').hidden=!p; $('cancel').hidden=!profiles.length&&!quick;
  $('save').textContent=quick?'Подключиться':'Сохранить';
  $('password').required=quick;
  for(const field of fields) $(field).value=p?.[field]??(field==='port'?22:'');
  $('groups').replaceChildren(...Array.from(new Set(profiles.map(x=>x.group).filter(Boolean)),g=>new Option(g,g)));
  pick(p?.color??0); setLock(!!p); $('home').scrollTop=0;
}
function startPage(){
  search.value='';
  $('home').scrollTop=0;
  overview();
}
function overview(){
  if(!profiles.length) return edit();
  discard(); mode='list'; $('list').hidden=false; $('searchBox').hidden=false;
  render();
}
function render(){
  if(mode!=='list') return;
  const list=$('list'), q=search.value.toLocaleLowerCase().trim();
  const matches=profiles.filter(p=>[p.name,p.group,p.login,endpoint(p)].join(' ').toLocaleLowerCase().includes(q));
  list.replaceChildren();
  if(!matches.length){
    list.append(el('h2','','Ничего не найдено'),el('p','empty','Измените запрос или очистите поиск.'));
    return;
  }
  const groups=new Map();
  const cmp=(a,b)=>a.localeCompare(b,'ru',{numeric:true});
  matches.sort((a,b)=>Number(b.favorite)-Number(a.favorite)||cmp(a.group,b.group)||cmp(a.name,b.name));
  for(const p of matches){
    const key=p.favorite?null:p.group;
    if(!groups.has(key)){
      const section=el('section','group'),grid=el('div','grid');
      section.append(el('h2','',key===null?'Избранное':key||'Мои подключения'),grid);
      list.append(section); groups.set(key,grid);
    }
    const card=el('div','connection'); card.dataset.color=p.color;
    const open=button('Подключиться к '+p.name,'connect',()=>connect(p),'terminal');
    open.title=p.name+'\n'+p.login+'@'+endpoint(p);
    const title=el('span','title',p.name);
    if([...sessions.values()].some(s=>s.p.id===p.id&&s.status==='ready')) title.prepend(el('i','live'));
    open.append(title,el('span','addressText',p.login+'@'+endpoint(p)));
    const actions=el('div','controls');
    const star=button(p.favorite?'Убрать из избранного':'В избранное','tool',()=>send('star',{id:p.id}),'star');
    if(p.favorite) star.replaceChildren(icon('star',true));
    actions.append(star,button('Изменить '+p.name,'tool',()=>edit(p),'edit'));
    card.oncontextmenu=e=>{e.preventDefault();edit(p);};
    card.append(open,actions); groups.get(key).append(card);
  }
}
function goNew(quick){
  showTab(''); edit(null,quick); $(quick?'host':'name').focus();
}
$('new').onclick=()=>goNew(false);
$('quick').onclick=()=>goNew(true);
$('cancel').onclick=overview;
search.oninput=render;
search.onkeydown=e=>{if(e.key==='Enter') $('list').querySelector('.connect')?.click();};
editor.onsubmit=e=>{
  e.preventDefault();
  const data=Object.fromEntries(fields.map(k=>[k,$(k).value]));
  for(const field of ['host','login']) if(!data[field].trim()){ $(field).focus(); return; }
  data.port=Number(data.port); data.color=color;
  if(mode==='quick'){
    data.host=data.host.trim(); data.login=data.login.trim(); data.name=data.host;
    const secret=data.password; delete data.password; overview(); return launch(data,secret);
  }
  // Re-locking a draft keeps changes entered while the fields were unlocked.
  send('save',{...data,id:editing?.id||'',unlocked:explicitlyUnlocked,clear:$('clear').checked,connect:e.submitter===$('saveOpen')});
};
$('delete').onclick=async()=>{
  const id=editing.id;
  if(await ask('Удалить подключение?', [para('Плитка «'+editing.name+'» и сохранённый пароль будут удалены.')],'Удалить',true)) send('delete',{id});
};
const para=text=>el('p','',text);
const modal=$('dialog');
let queue=Promise.resolve();
function ask(title,nodes,confirm='ОК',danger=false,focus=null,cancel='Отмена',onOpen=null){
  const task=queue.then(()=>new Promise(resolve=>{
    $('modalTitle').textContent=title;
    $('modalBody').replaceChildren(...nodes);
    $('confirm').textContent=confirm; $('confirm').classList.toggle('danger',danger);
    $('reject').textContent=cancel||''; $('reject').hidden=!cancel;
    $('confirm').disabled=false;
    $('modalForm').onsubmit=e=>{e.preventDefault();modal.close('yes');};
    $('dismiss').onclick=$('reject').onclick=()=>modal.close('no');
    modal.returnValue='no';
    modal.onclose=()=>{ $('modalBody').replaceChildren(); resolve(modal.returnValue==='yes'); };
    modal.showModal();
    (focus||(danger?$('reject'):$('confirm'))).focus(); onOpen?.();
  }));
  queue=task.catch(()=>{}); return task;
}
$('help').onclick=()=>ask('Metro SSH',[
  para('Нажмите на плитку сервера, чтобы открыть терминал. Карандаш или правая кнопка мыши открывает настройки. Звезда переносит плитку в избранное.'),
  para('Вход по логину и паролю. Оставьте пароль пустым, чтобы вводить его при каждом подключении. Замок защищает от случайных правок. Хранилище зашифровано для вашей учётной записи Windows.'),
  para('Ctrl+N — добавить сервер. Ctrl+T — быстрый вход. Ctrl+F — поиск. Ctrl+Tab — переключить вкладку. Ctrl+Shift+W — закрыть сеанс.'),
  para('В терминале используйте Ctrl+Shift+C для копирования и Ctrl+Shift+V для вставки.'),
  para('Версия 1.0.1  ·  SSH.NET  ·  xterm.js')
],'Понятно',false,null,null);
$('theme').onclick=async()=>{
  const row=el('div','themes');
  const current=Number(document.body.dataset.theme);
  let picked=current;
  ['Индиго','Океан','Малахит','Графит'].forEach((name,i)=>{
    const b=button(name,'secondary',()=>{document.body.dataset.theme=i;picked=i;});
    b.style.background=['#221953','#002d54','#073939','#202431'][i]; row.append(b);
  });
  const result=await ask('Оформление',[para('Цвет начального экрана'),row],'Применить');
  document.body.dataset.theme=current;
  if(result) send('theme',{index:picked});
};
$('keys').onclick=()=>send('keys');
async function showKeys(keys){
  const nodes=[para('Сверяйте отпечаток с администратором перед первым входом. Удаляйте ключ только после подтверждённой замены на сервере.')];
  if(!keys.length) nodes.push(para('Сохранённых ключей пока нет.'));
  for(const pair of keys){
    const row=el('div','line'),content=el('div','',pair.endpoint);
    content.append(el('code','',pair.digest));
    row.append(content,button('Удалить ключ','round small',async()=>{
      modal.close('no');
      if(await ask('Забыть ключ?', [para(pair.endpoint),para('При следующем входе потребуется снова проверить отпечаток.')],'Забыть',true)) send('forget',{endpoint:pair.endpoint});
    },'trash'));
    nodes.push(row);
  }
  await ask('Ключи серверов',nodes,'Закрыть',false,null,null);
}
function parseHosts(text){
  let entry=null;
  const items=[];
  function finish(){
    if(!entry||entry.skip||!entry.names.length||!Number.isInteger(entry.port)||entry.port<1||entry.port>65535) return;
    for(const name of entry.names){
      const host=entry.host||name;
      if(/[%\s*?!]/.test(host)) continue;
      items.push({name,host,login:entry.user||'',port:entry.port,color:items.length%8,group:'OpenSSH'});
    }
  }
  for(const line of text.split(/\r?\n/)){
    const match=line.trim().match(/^(\w+)(?:\s*=\s*|\s+)([^#]+)/);
    if(!match) continue;
    const k=match[1].toLowerCase(),v=match[2].trim().replace(/^"|"$/g,'');
    if(k==='host'||k==='match'){
      finish();
      entry=k==='host'?{names:v.split(/\s+/).filter(n=>n&&!/[*?!%]/.test(n)),port:22}:null;
    }else if(entry){
      if(k==='hostname') entry.host=v;
      if(k==='user') entry.user=v;
      if(k==='port') entry.port=Number(v);
      if(k==='proxyjump'||k==='proxycommand') entry.skip=true;
    }
  }
  finish(); return items;
}
$('import').onclick=async()=>{
  const file=el('input'); file.type='file';
  const fallback=el('input'); fallback.maxLength=128; fallback.placeholder='Для записей без User';
  const label=el('label','','Логин по умолчанию');label.append(fallback);
  const info=para('Выберите файл config из папки .ssh.');
  let items=[];
  file.onchange=async()=>{
    items=[]; $('confirm').disabled=true;
    const data=file.files[0]; if(!data) return;
    if(data.size>1048576){info.textContent='Максимальный размер файла — 1 МБ.';return;}
    try {items=parseHosts(await data.text());}
    catch {info.textContent='Не удалось прочитать файл.';return;}
    if(items.length>1000){info.textContent='За один раз можно импортировать до 1000 записей.';return;}
    info.textContent=items.length?'Найдено подключений — '+items.length+'. '+items.slice(0,4).map(p=>p.name).join(', ')+(items.length>4?'…':''):'Подходящих записей нет.';
    fallback.required=items.some(p=>!p.login); $('confirm').disabled=!items.length;
  };
  if(await ask('Импорт из OpenSSH',[para('Будут добавлены адреса, порты и логины из отдельных секций Host. Общие правила, ключи и пароли не переносятся.'),file,info,label],'Импортировать',false,file,'Отмена',()=>{$('confirm').disabled=true;})){
    for(const item of items) item.login ||= fallback.value.trim();
    send('import',{items});
  }
};
