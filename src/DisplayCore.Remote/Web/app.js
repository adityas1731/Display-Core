'use strict';
const el=id=>document.getElementById(id);
let csrf='', serverId='', pending=false, refreshing=false, connected=false;
let pollTimer, retryDelay=1500, transientFeedback=false;
let refreshVersion=0, refreshAgain=false, readAbort;
let pairingSubmitting=false;
let pairingRetryAt=0, pairingCooldownTimer;
let updatingAccent=false;
let pairingGeneration=0;
// Unknown means the saved HttpOnly session has not been checked, not that it is unpaired.
let sessionState='unknown',connecting=false,recoveryNotBefore=0;
// Appearance preference is local to this browser; it never changes server settings.
const systemTheme=window.matchMedia('(prefers-color-scheme: dark)');
function renderTheme(){
  const dark=document.documentElement.dataset.theme==='dark'||(!document.documentElement.dataset.theme&&systemTheme.matches);
  el('theme').setAttribute('aria-label',dark?'Switch to light mode':'Switch to dark mode');
  el('theme').setAttribute('aria-pressed',String(dark));
  el('theme').querySelector('path').setAttribute('d',dark?'M12 3v2m0 14v2M3 12h2m14 0h2M5.6 5.6 7 7m10 10 1.4 1.4M5.6 18.4 7 17m10-10 1.4-1.4M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0':'M20 15.5A8.5 8.5 0 0 1 8.5 4 8.5 8.5 0 1 0 20 15.5Z');
}
try{const saved=localStorage.getItem('displaycore-theme');if(saved==='light'||saved==='dark')document.documentElement.dataset.theme=saved;}catch{}
el('theme').addEventListener('click',()=>{
  const theme=el('theme').getAttribute('aria-pressed')==='true'?'light':'dark';
  document.documentElement.dataset.theme=theme;try{localStorage.setItem('displaycore-theme',theme);}catch{}
  renderTheme();
});
systemTheme.addEventListener('change',renderTheme);renderTheme();
el('address').textContent=location.origin;
el('copy-address').addEventListener('click',async()=>{
  try{if(!navigator.clipboard)throw new Error();await navigator.clipboard.writeText(location.origin);el('feedback').textContent='Address copied.';}
  catch{const selection=window.getSelection(),range=document.createRange();range.selectNodeContents(el('address'));selection.removeAllRanges();selection.addRange(range);el('feedback').textContent='Select and copy the server address.';}
});
function profileIcon(){
  const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
  svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('class','profile-icon');svg.setAttribute('aria-hidden','true');
  const shape=document.createElementNS(svg.namespaceURI,'path');shape.setAttribute('d','M3 3h18v13H3zM9 21h6M12 16v5');svg.append(shape);return svg;
}
function rememberedServer(){try{return localStorage.getItem('displaycore-server');}catch{return serverId;}}
function rememberServer(id){serverId=id;try{localStorage.setItem('displaycore-server',id);}catch{/* Storage may be unavailable in private browsing. */}}
function loadPairingQr(){
  pairingGeneration++;
  clearPairingInteraction();
  history.replaceState(null,'',location.pathname); // Scrub every QR navigation, including same-tab hash changes.
  el('code-field').hidden=false;
}
loadPairingQr();
window.addEventListener('hashchange',loadPairingQr);
function usePairingCode(){pairingGeneration++;clearPairingInteraction();el('code-field').hidden=false;}
function clearPairingInteraction(){
  window.TouchEcho?.cancel();el('touch-echo').hidden=true;
  el('pair-form').hidden=false;el('pair-help').hidden=false;el('approval-hint').hidden=false;
}
function updatePairButton(){el('pair-button').disabled=pairingSubmitting||Date.now()<pairingRetryAt;}
function applyAccent(color){
  if(typeof color!=='string'||!/^#[0-9a-f]{6}$/i.test(color))return;
  const rgb=[1,3,5].map(start=>parseInt(color.slice(start,start+2),16));
  const linear=rgb.map(value=>{const v=value/255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4;});
  const luminance=.2126*linear[0]+.7152*linear[1]+.0722*linear[2];
  const style=document.documentElement.style;
  style.setProperty('--accent',color);
  style.setProperty('--accent-ink',1.05/(luminance+.05)>=(luminance+.05)/.05?'#ffffff':'#000000');
  style.setProperty('--active','rgba('+rgb.join(',')+',0.14)');
}
async function refreshAccent(){
  if(updatingAccent||refreshing||connecting||pairingSubmitting)return;
  updatingAccent=true;
  try{await serverInfo();}
  catch{/* Appearance failure must not clear pairing input or replace action feedback. */}
  finally{updatingAccent=false;}
}
async function request(path,options={}){
  let response,data;
  const controller=new AbortController();
  if(path==='state'||path==='me')readAbort=controller;
  const timeout=setTimeout(()=>controller.abort(),path.endsWith('/apply')?60000:options.method==='POST'?5000:3000);
  try{
    response=await fetch('/api/v1/'+path,{credentials:'same-origin',cache:'no-store',...options,signal:controller.signal});
    try{data=await response.json();}catch(error){if(controller.signal.aborted)throw error;throw failure('response','DisplayCore returned an unreadable response. Refresh and try again.');}
  }catch(error){if(response&&!controller.signal.aborted)throw error;throw failure('network','Cannot reach DisplayCore. Check Wi-Fi, then refresh.');}
  finally{clearTimeout(timeout);if(readAbort===controller)readAbort=undefined;}
  if((path==='pair'||path==='pair/claim')&&(response.status===401||response.status===429)){
    const error=new Error(response.status===429?'Too many attempts. Wait a minute, then get a new code on your PC.':'Pairing failed. Get a new QR or code on your PC.');
    error.pairingRejected=true;
    if(response.status===429){const delay=Number(response.headers.get('Retry-After'));error.cooldownSeconds=Number.isInteger(delay)&&delay>0&&delay<=60?delay:60;}
    throw error;
  }
  if(response.status===401||response.status===403){csrf='';showPairing();throw failure('auth','Pairing is required. This device may have been revoked or expired.');}
  if(!response.ok){const results={validation_rejected:'Windows rejected this profile before applying it.',apply_failed:'The profile could not be applied. Check DisplayCore on the PC.',verification_failed:'Windows could not verify the final display configuration. Check the PC.',rollback_succeeded:'The change failed. The previous display configuration was restored.',rollback_failed:'The change failed and the previous configuration could not be restored. Check the PC now.',not_found:'This profile no longer exists. Refresh the list.'};
    const error=failure(response.status===409||response.status===429?'busy':response.status===503?'network':'response',results[data.status]|| (response.status===409?'Updating DisplayCore state…':response.status===429?'Too many attempts. Wait a minute, then try again.':'The request was rejected. Check the PC and try again.'));
    const delay=Number(response.headers.get('Retry-After'));error.retryMs=Number.isFinite(delay)&&delay>0?Math.min(delay,60)*1000:response.status===429?60000:1500;throw error;}
  return data;
}
function failure(kind,message){const error=new Error(message);error.kind=kind;return error;}
function schedulePoll(){clearTimeout(pollTimer);if(document.hidden)return;pollTimer=setTimeout(()=>{refreshVisible();if(!refreshing&&!connecting)schedulePoll();},Math.max(retryDelay,recoveryNotBefore-Date.now()));}
function readFailure(error){
  if(error.kind==='auth'){showPairing();recoveryNotBefore=0;}
  else if(error.kind==='network'||!csrf){
    const wasConnected=connected;
    status('Connection lost · Reconnecting…',false);lock(false);
    el('retry').hidden=false;
    retryDelay=error.kind==='busy'?error.retryMs:wasConnected?1000:Math.min(retryDelay*2,2000);
    if(!csrf&&error.kind==='busy')recoveryNotBefore=Math.max(recoveryNotBefore,Date.now()+error.retryMs);
  }else{
    // An HTTP response proves the listener is reachable. Preserve cards and authentication.
    status('● Connected',true);lock(false);retryDelay=error.kind==='busy'?error.retryMs:3000;
  }
  el('feedback').textContent=error.message;transientFeedback=true;
}
async function awaitApproval(data,generation){
  if(!data.receipt)return data;
  return TouchEcho.pair(data,{request,isCurrent:()=>generation===pairingGeneration});
}
function status(text,ok){el('connection').textContent=text.replace(/^● /,'');connected=ok;el('connection-card').classList.toggle('connected',ok);}
function showPairing(){sessionState='unpaired';clearPairingInteraction();el('pairing').hidden=false;el('control').hidden=true;el('retry').hidden=false;el('logout').hidden=true;status('Not paired',false);}
function lock(value){pending=value;document.querySelectorAll('#profiles button,#refresh,#logout').forEach(b=>b.disabled=value||!connected);}
async function refresh(){
  if(pending)return;
  if(refreshing){refreshAgain=true;return;}
  refreshing=true;
  const version=refreshVersion;
  try{
    if(!csrf){
      const me=await request('me');
      const remembered=rememberedServer();
      if(remembered&&remembered!==me.serverId){csrf='';throw failure('auth','This is a different DisplayCore installation. Pair explicitly on the PC.');}
      csrf=me.csrfToken;serverId=me.serverId;sessionState='paired';
    }
    const state=await request('state');
    if(version!==refreshVersion||pending)return; // A pre-Apply poll cannot overwrite the final transaction.
    if(state.serverId!==serverId){csrf='';throw failure('auth','This is a different DisplayCore installation. Pair explicitly on the PC.');}
    applyAccent(state.accentColor);status('● Connected',true);retryDelay=1500;recoveryNotBefore=0;
    if(transientFeedback){el('feedback').textContent='';transientFeedback=false;}
    el('pairing').hidden=true;el('control').hidden=false;el('retry').hidden=true;el('logout').hidden=false;el('current').textContent=state.currentProfile;
    el('profiles').replaceChildren();
    for(const profile of state.profiles){
      const card=document.createElement('article');card.className='profile'+(profile.current?' active':'');
      card.append(profileIcon());
      const info=document.createElement('div'),name=document.createElement('h3'),count=document.createElement('p');
      name.textContent=profile.name;count.textContent=profile.displayCount+' display'+(profile.displayCount===1?'':'s');info.append(name,count);card.append(info);
      if(profile.current){const badge=document.createElement('span');badge.className='badge';badge.textContent='CURRENT';card.append(badge);}
      else {const button=document.createElement('button');button.textContent='Apply';button.addEventListener('click',()=>apply(profile.id,profile.name,button));card.append(button);}
      el('profiles').append(card);
    }
    if(!state.profiles.length){const empty=document.createElement('p');empty.className='empty-profiles';empty.textContent='No saved profiles. Create one in DisplayCore on your PC.';el('profiles').append(empty);}
    lock(false);
  }catch(error){if(version===refreshVersion)readFailure(error);}
  finally{refreshing=false;el('refresh').disabled=pending;
    if(refreshAgain&&!pending){refreshAgain=false;refresh();}else schedulePoll();}
}
async function apply(id,name,button){
  if(pending||!connected)return;
  refreshVersion++;readAbort?.abort();refreshAgain=false;
  clearTimeout(pollTimer);lock(true);button.textContent='Applying…';transientFeedback=false;el('feedback').textContent='Applying '+name+'…';
  try{const result=await request('profiles/'+encodeURIComponent(id)+'/apply',{method:'POST',headers:{'X-DisplayCore-CSRF':csrf}});
    el('feedback').textContent=result.succeeded?'Applied '+name+'.':'Display change failed: '+result.status.replaceAll('_',' ');
  }catch(error){if(error.kind==='network'||error.kind==='auth')readFailure(error);else el('feedback').textContent=error.message;}
  finally{button.textContent='Apply';lock(false);if(csrf)await refresh();else schedulePoll();}
}
el('pair-form').addEventListener('submit',async event=>{
  event.preventDefault();if(pairingSubmitting||Date.now()<pairingRetryAt)return;
  const name=el('name').value.trim(),code=el('code').value.replace(/\s/g,'');
  if(!name||name.length>60||/[\u0000-\u001f\u007f-\u009f]/.test(name)){el('feedback').textContent='Enter a device name.';return;}
  if(!/^[0-9]{6}$/.test(code)){el('feedback').textContent='Enter the six-digit code from your PC.';return;}
  if(!window.TouchEcho){el('feedback').textContent='Pairing controls could not load. Reload this page.';return;}
  const generation=pairingGeneration;
  pairingSubmitting=true;updatePairButton();el('feedback').textContent='Pairing…';
  try{const admission=await request('pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({code,name})});
    const data=await awaitApproval(admission,generation);
    rememberServer(data.serverId);usePairingCode();el('code').value='';el('feedback').textContent='Device paired.';await refresh();
  }catch(error){
    if(error.pairingRejected&&generation===pairingGeneration)usePairingCode(); // An old rejection must not erase a newly scanned QR.
    if(error.cooldownSeconds){
      pairingRetryAt=Date.now()+error.cooldownSeconds*1000;clearTimeout(pairingCooldownTimer);
      pairingCooldownTimer=setTimeout(updatePairButton,error.cooldownSeconds*1000);
    }
    if(generation===pairingGeneration||error.pairingRejected||error.cooldownSeconds)el('feedback').textContent=error.message;
  }finally{clearPairingInteraction();pairingSubmitting=false;updatePairButton();}
});
el('refresh').addEventListener('click',refresh);
el('logout').addEventListener('click',async()=>{
  if(pending||refreshing||!connected)return;lock(true);
  try{await request('logout',{method:'POST',headers:{'X-DisplayCore-CSRF':csrf}});csrf='';showPairing();el('feedback').textContent='This browser is unpaired.';}catch(error){el('feedback').textContent=error.message;}finally{lock(false);}
});
async function serverInfo(){const info=await request('public/info');applyAccent(info.accentColor);el('server').textContent='Connected to '+info.name;}
async function connect(){
  if(pairingSubmitting||pending||connecting||Date.now()<recoveryNotBefore)return;
  connecting=true;el('retry').disabled=true;
  try{
    // Wait for both reads to settle before permitting another attempt. Appearance failure
    // must not overturn a successful authenticated handshake or replay a mutation.
    const [info]=await Promise.allSettled([serverInfo(),refresh()]);
    if(info.status==='rejected'&&!connected)readFailure(info.reason);
  }finally{connecting=false;el('retry').disabled=false;schedulePoll();}
}
el('retry').addEventListener('click',connect);
document.documentElement.dataset.ready='true';el('startup-error').hidden=true;
connect();
function refreshVisible(){if(!document.hidden&&!pending&&!pairingSubmitting&&!connecting){if(csrf)refresh();else if(sessionState==='unknown')connect();else refreshAccent();}}
document.addEventListener('visibilitychange',()=>{if(!document.hidden){retryDelay=1500;refreshVisible();schedulePoll();}else clearTimeout(pollTimer);});
