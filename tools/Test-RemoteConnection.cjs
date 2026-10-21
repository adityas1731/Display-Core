'use strict';
// Isolated HTTP/browser fixtures only. No real phone, profile, credential, discovery or firewall changes.
const assert=require('node:assert/strict'),path=require('node:path'),http=require('node:http');
const {chromium}=require('playwright');
const web=require('./RemoteWebFixture.cjs')(path.resolve(__dirname,'../src/DisplayCore.Remote/Web'));
let checks=0;
const check=(value,label)=>{assert.ok(value,label);checks++;};
const server=http.createServer((req,res)=>{
  const file=req.url==='/'?'index.html':req.url.slice(1),body=web.get(file);
  if(!body){res.writeHead(404);res.end();return;}
  res.setHeader('Content-Security-Policy',web.csp(req.headers.host));
  res.setHeader('Content-Type',file.endsWith('.js')?'text/javascript':file.endsWith('.css')?'text/css':'text/html');
  res.setHeader('Content-Length',body.length);res.end(body);
});
(async()=>{
  await new Promise(r=>server.listen(0,'127.0.0.1',r));const base='http://127.0.0.1:'+server.address().port;
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try{
    async function fixture(options={}){
      const f={offline:false,infoStatus:200,meStatus:200,meDelay:0,serverId:'fixture',posts:0,meReads:0,stateReads:0,infoReads:0,active:0,maxActive:0,errors:[],requests:[],...options};
      f.context=await browser.newContext({viewport:{width:390,height:844}});
      await f.context.addCookies([{name:'fixture-session',value:'synthetic-only',url:base,httpOnly:true,sameSite:'Strict'}]);
      if(f.remembered)await f.context.addInitScript(id=>localStorage.setItem('displaycore-server',id),f.remembered);
      f.page=await f.context.newPage();f.page.on('pageerror',e=>f.errors.push(e.message));f.page.on('request',r=>f.requests.push(r.url()));
      await f.page.route('**/api/v1/**',async route=>{
        const p=new URL(route.request().url()).pathname;
        if(route.request().method()==='POST'){f.posts++;return route.fulfill({status:400,json:{error:'no_mutations_in_fixture'}});}
        f.active++;f.maxActive=Math.max(f.maxActive,f.active);
        try{
          if(p.endsWith('/me'))f.meReads++;
          if(p.endsWith('/state'))f.stateReads++;
          if(p.endsWith('/public/info'))f.infoReads++;
          if(f.offline)return await route.abort();
          if(p.endsWith('/public/info'))return await route.fulfill({status:f.infoStatus,json:{name:'RECOVERY PC',serverId:f.serverId,accentColor:'#007A55'}});
          if(p.endsWith('/me')){
            if(f.meDelay)await new Promise(r=>setTimeout(r,f.meDelay));
            if(f.meStatus!==200)return await route.fulfill({status:f.meStatus,headers:{'Retry-After':'2'},json:{error:'fixture'}});
            return await route.fulfill({json:{serverId:f.serverId,csrfToken:'fixture-csrf'}});
          }
          return await route.fulfill({json:{serverId:f.serverId,currentProfile:'Work',profiles:[]}});
        }catch{/* A timed-out read/context may already have been cancelled. */}
        finally{f.active--;}
      });
      f.open=()=>f.page.goto(base);
      f.connected=()=>f.page.locator('#control').waitFor({state:'visible',timeout:7000});
      f.close=async()=>{check(f.errors.length===0,'no page exceptions');check(f.posts===0,'no pairing/claim/Apply/logout replay');await f.context.close();};
      return f;
    }
    {
      const f=await fixture({offline:true});await f.open();
      await f.page.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));
      check(!await f.page.locator('#pairing').isVisible(),'unknown session is not labeled unpaired');
      check(!await f.page.locator('#pairing').isVisible(),'outage does not open pairing form');
      const before=f.meReads;f.offline=false;await f.connected();
      check(f.meReads>before,'initial outage automatically retries saved-session handshake');
      check((await f.page.locator('#server').textContent()).includes('RECOVERY PC'),'server metadata recovers too');
      check((await f.context.cookies()).some(c=>c.name==='fixture-session'&&c.httpOnly),'existing cookie retained');
      await f.close();
    }
    for(const meStatus of [503,500]){
      const f=await fixture({meStatus});await f.open();
      await f.page.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));
      check(!await f.page.locator('#pairing').isVisible(),'transient HTTP failure is not unpaired');
      f.meStatus=200;await f.connected();check(f.stateReads===1,'recovery reads final state once');await f.close();
    }
    {
      const f=await fixture({infoStatus:503});await f.open();await f.connected();
      check(await f.page.locator('#control').isVisible(),'appearance failure cannot undo a successful session check');
      check(await f.page.locator('#connection').textContent()==='Connected','appearance failure cannot show a false disconnect');await f.close();
    }
    {
      const f=await fixture({meStatus:429});await f.open();await f.page.waitForFunction(()=>document.getElementById('feedback').textContent.includes('Too many'));
      const before=f.meReads;f.meStatus=200;
      await f.page.evaluate(()=>{for(let i=0;i<20;i++)document.dispatchEvent(new Event('visibilitychange'));});
      await f.page.waitForTimeout(600);check(f.meReads===before,'visibility burst respects initial Retry-After');
      await f.connected();check(f.meReads===before+1,'one handshake after cooldown');await f.close();
    }
    for(const meStatus of [401,403]){
      const f=await fixture({meStatus});await f.open();await f.page.locator('#pairing').waitFor({state:'visible'});
      await f.page.locator('#name').fill('Keep this name');await f.page.locator('#code').fill('123456');
      const before=f.meReads;await f.page.waitForTimeout(2300);
      check(f.meReads===before,'definitive authorization denial does not auto-loop');
      check(await f.page.locator('#connection').textContent()==='Not paired','actual denial shows unpaired');
      check(await f.page.locator('#name').inputValue()==='Keep this name','input survives appearance polls');
      check(!await f.page.locator('#control').isVisible(),'no unauthorized profiles');await f.close();
    }
    {
      const f=await fixture({remembered:'original-installation'});await f.open();await f.page.locator('#pairing').waitFor({state:'visible'});
      check(f.stateReads===0,'different server identity never reads profiles');
      check(await f.page.evaluate(()=>localStorage.getItem('displaycore-server'))==='original-installation','identity is not silently replaced');await f.close();
    }
    {
      const f=await fixture({meDelay:400});await f.open();
      await f.page.evaluate(()=>{for(let i=0;i<30;i++)document.dispatchEvent(new Event('visibilitychange'));document.getElementById('retry').click();});
      await f.connected();check(f.meReads===1,'reconnect triggers coalesce');check(f.maxActive<=2,'one parallel handshake, not overlapping attempts');await f.close();
    }
    {
      const f=await fixture({meDelay:4500});await f.open();
      await f.page.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));
      check(!await f.page.locator('#control').isVisible(),'slow read cannot grant access');f.meDelay=0;await f.connected();await f.close();
    }
    for(const meStatus of [200,401]){
      const f=await fixture({meStatus});await f.page.route('**/touch-echo.js',r=>r.abort());await f.open();
      if(meStatus===200){await f.connected();check(await f.page.locator('#startup-error').isHidden(),'saved session works without consent asset');}
      else{
        await f.page.locator('#pairing').waitFor({state:'visible'});await f.page.locator('#name').fill('Phone');await f.page.locator('#code').fill('123456');await f.page.locator('#pair-button').click();
        check((await f.page.locator('#feedback').textContent()).includes('controls could not load'),'missing consent helper has clear failure before POST');
      }
      await f.close();
    }
    {
      const f=await fixture();let release;const gate=new Promise(r=>release=r);
      await f.page.route('**/touch-echo.js',async r=>{await gate;await r.continue();});
      try{
        await f.page.goto(base,{waitUntil:'commit'});await f.connected();
        check(await f.page.locator('#startup-error').isHidden(),'saved session does not wait for a stalled consent download');
        check(await f.page.evaluate(()=>window.TouchEcho===undefined),'recovery completes before optional consent script loads');
      }finally{release();}
      await f.close();
    }
    {
      const f=await fixture();await f.page.route('**/app.js',r=>r.abort());await f.open();
      await f.page.locator('#startup-error').waitFor({state:'visible',timeout:6500});
      check(await f.page.locator('#startup-error a').getAttribute('href')==='/','plain same-origin reload fallback');
      check(!f.requests.some(u=>u.endsWith('/app.css')),'first render needs no stylesheet request');
      check(await f.page.locator('body').evaluate(e=>getComputedStyle(e).backgroundColor)==='rgb(247, 245, 240)','initial shell has its styling');
      await f.close();
    }
    {
      const f=await fixture();let release;const gate=new Promise(r=>release=r);
      await f.page.route('**/app.js',async r=>{await gate;await r.continue();});
      await f.page.goto(base,{waitUntil:'commit'});await f.page.locator('#startup-error').waitFor({state:'visible',timeout:6500});
      check(await f.page.locator('.brand').isVisible(),'shell renders while core download stalls');release();await f.connected();
      check(await f.page.locator('#startup-error').isHidden(),'late successful startup clears fallback');
      await f.page.evaluate(()=>{const s=document.createElement('script');s.textContent='window.badInline=true';document.head.append(s);});
      check(await f.page.evaluate(()=>window.badInline===undefined),'CSP still rejects arbitrary inline scripts');await f.close();
    }
    console.log(`PASS ${checks} connection recovery/bootstrap assertions; synthetic Chromium, not physical Safari latency acceptance.`);
  }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);server.close();process.exitCode=1;});
