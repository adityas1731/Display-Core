'use strict';
// Browser-only contract/layout tests. No real profiles, credentials, LAN binding or Windows mutations.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require('playwright');
const assets = path.resolve(__dirname, '../src/DisplayCore.Remote/Web');
const sizes = [[320,568], [375,667], [390,844], [430,932]];
const profileName = '<img src=x onerror=alert(1)> A very long saved profile name that must wrap safely on a small phone';
let paired = false, current = 'one', applyCalls = 0, failure = false;
let pairingFailure = false, pairingCalls = 0, lastPairPayload;
let pairingDenied=false;
let approvalRequired=false, desktopApproved=false, approvalCancelled=false;
let approvalExpiresIn=60000,phoneApproved=false,echoSocket,echoInputs=[],echoSnapshot={},echoDelay=0;
function publishEcho(){
  const socket=echoSocket;if(!socket)return;
  const message=JSON.stringify(approvalCancelled?{type:'closed'}:{type:'state',state:{...echoSnapshot,desktopApproved,mobileApproved:phoneApproved}});
  if(echoDelay)setTimeout(()=>{if(echoSocket===socket)socket.send(message);},echoDelay);else socket.send(message);
}
const testBootstrap='q'.repeat(43), oldBootstrap='s'.repeat(43);
let accentColor = '#007A55';
const profiles = () => [
  {id:'one',name:'All displays',displayCount:3,current:current==='one'},
  {id:'two',name:profileName,displayCount:1,current:current==='two'}
];
const server = http.createServer(async (req,res) => {
  res.setHeader('Content-Security-Policy', "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self' ws://"+req.headers.host+"; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'");
  const json = (status,body) => {res.writeHead(status, {'Content-Type':'application/json'});res.end(JSON.stringify(body));};
  const url = new URL(req.url,'http://localhost');
  if(url.pathname==='/api/v1/public/info')return json(200,{name:'TEST PC',serverId:'test-server',accentColor});
  if(url.pathname==='/api/v1/pair'){
    pairingCalls++;let body='';for await(const chunk of req)body+=chunk;
    lastPairPayload=JSON.parse(body);
    if(pairingFailure){res.setHeader('Retry-After','2');return json(429,{error:'pairing_locked'});}
    if(pairingDenied)return json(401,{error:'pairing_denied'});
    if(approvalRequired){phoneApproved=false;echoInputs=[];echoSnapshot={sequence:0,type:'pending',progress:0,active:false};return json(202,{receipt:'r'.repeat(43),expiresAt:new Date(Date.now()+approvalExpiresIn).toISOString(),interaction:'touch-echo'});}
    paired=true;return json(200,{serverId:'test-server'});
  }
  if(url.pathname==='/api/v1/pair/claim'){
    if(approvalCancelled)return json(401,{error:'pairing_denied'});
    if(!desktopApproved||!phoneApproved)return json(202,{status:'pending'});
    paired=true;return json(200,{serverId:'test-server'});
  }
  if(url.pathname.startsWith('/api/')&&!paired)return json(401,{error:'authentication_required'});
  if(url.pathname==='/api/v1/me')return json(200,{serverId:'test-server',csrfToken:'test-only-csrf'});
  if(url.pathname==='/api/v1/state')return json(200,{serverId:'test-server',currentProfile:current==='one'?'All displays':profileName,profiles:profiles(),accentColor});
  if(url.pathname.endsWith('/apply')){
    assert.equal(req.headers['x-displaycore-csrf'],'test-only-csrf');
    applyCalls++;await new Promise(resolve=>setTimeout(resolve,500));
    if(failure)return json(422,{status:'rollback_failed',succeeded:false});
    current=url.pathname.split('/')[4];return json(200,{status:'success',succeeded:true,finalTopologyVerified:true});
  }
  if(url.pathname==='/api/v1/logout'){paired=false;return json(200,{status:'logged_out'});}
  const file=url.pathname==='/'||url.pathname==='/pair'?'index.html':url.pathname.slice(1);
  if(!['index.html','app.css','app.js','touch-echo.js'].includes(file))return json(404,{error:'not_found'});
  res.setHeader('Content-Type',file.endsWith('.js')?'text/javascript':file.endsWith('.css')?'text/css':'text/html');
  res.end(fs.readFileSync(path.join(assets,file)));
});

(async()=>{
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const base='http://127.0.0.1:'+server.address().port;
  const browser=await chromium.launch({channel:'chrome',headless:true});
  let checks=0;
  try{
    for(const [width,height] of sizes){
      paired=false;current='one';applyCalls=0;failure=false;
      const context=await browser.newContext({viewport:{width,height},colorScheme:'light'});
      const page=await context.newPage();const errors=[];page.on('pageerror',error=>errors.push(error.message));
      async function fits(label){
        assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth),true,label+' must not scroll horizontally');
        checks++;
      }
      await page.goto(base+'/pair#token='+testBootstrap);await page.locator('#pairing').waitFor({state:'visible'});
      assert.equal(new URL(page.url()).hash,'');assert.equal(await page.locator('#code-field').isVisible(),true);
      assert.equal(await page.locator('#name').isVisible(),true);checks++;
      await page.locator('#name').fill('QR phone');
      const callsBefore=pairingCalls;
      await page.locator('#pair-form').evaluate(form=>form.dispatchEvent(new Event('submit',{cancelable:true,bubbles:true})));
      assert.equal(pairingCalls,callsBefore);checks++; // Legacy QR token cannot bypass mandatory code.
      await fits('QR pairing '+width);
      await page.goto(base);await page.locator('#pairing').waitFor({state:'visible'});
      assert.equal(await page.locator('#code').getAttribute('placeholder'),null);checks++;
      await fits('Code pairing '+width);await page.locator('#name').fill('QA phone');await page.locator('#code').fill('123456');
      await page.locator('#pair-button').click();await page.locator('#control').waitFor({state:'visible'});
      await page.locator('#profiles article').nth(1).waitFor();await fits('Profiles '+width);
      assert.equal(await page.locator('#profiles img').count(),0);assert.equal(await page.locator('.badge').textContent(),'CURRENT');
      const apply=page.locator('#profiles button');assert.ok((await apply.boundingBox()).height>=46);
      await apply.click();assert.equal(await apply.isDisabled(),true);await apply.click({force:true});
      await page.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Applied '));
      assert.equal(applyCalls,1);await page.waitForFunction(name=>document.getElementById('current').textContent===name,profileName);
      await fits('Apply success '+width);
      failure=true;await page.locator('#profiles button').click();
      await page.waitForFunction(()=>document.getElementById('feedback').textContent.includes('could not be restored'));
      await fits('Failure '+width);
      await page.route('**/api/v1/**',route=>route.abort());await page.locator('#refresh').click();
      await page.waitForFunction(()=>document.getElementById('connection').textContent.includes('Connection lost'));
      assert.equal(await page.locator('#refresh').isEnabled(),true);await fits('Disconnected '+width);
      await page.unroute('**/api/v1/**');await page.locator('#refresh').click();
      await page.waitForFunction(()=>document.getElementById('connection').textContent.includes('Connected'));
      paired=false;await page.locator('#refresh').click();await page.locator('#pairing').waitFor({state:'visible'});
      await fits('Revoked '+width);
      await page.emulateMedia({colorScheme:'dark'});await fits('Dark pairing '+width);
      assert.deepEqual(errors,[]);checks+=8;await context.close();
      console.log(`PASS ${width}x${height}: pairing, list, safe text, progress/duplicate prevention, success, rollback failure, disconnect/retry, revocation, dark mode`);
    }
    // Rate-limit feedback stays short and leaves the form alone; the server enforces the wait.
    paired=false;pairingFailure=true;pairingCalls=0;
    const cooldownContext=await browser.newContext({viewport:{width:390,height:844}});
    const cooldownPage=await cooldownContext.newPage();
    await cooldownPage.clock.install();
    await cooldownPage.goto(base);
    await cooldownPage.locator('#pairing').waitFor({state:'visible'});
    await cooldownPage.locator('#name').fill('QA phone');
    await cooldownPage.locator('#code').fill('123456');
    await cooldownPage.locator('#pair-button').click();
    const shortMessage='Too many attempts. Wait a minute, then get a new code on your PC.';
    await cooldownPage.waitForFunction(message=>document.getElementById('feedback').textContent===message,shortMessage);
    assert.equal(await cooldownPage.locator('#pair-button').isEnabled(),false);checks++;
    assert.equal(await cooldownPage.locator('#pair-button').textContent(),'Pair device');checks++;
    assert.equal(await cooldownPage.locator('#code').inputValue(),'123456');checks++;
    await cooldownPage.locator('#pair-form').evaluate(form=>form.dispatchEvent(new Event('submit',{cancelable:true,bubbles:true})));
    assert.equal(pairingCalls,1);checks++; // A forced submit cannot bypass the server-provided cooldown locally.
    await cooldownPage.clock.fastForward(65000);
    assert.equal(await cooldownPage.locator('#pair-button').isEnabled(),true);checks++;
    assert.equal(await cooldownPage.locator('#feedback').textContent(),shortMessage);checks++;
    assert.equal(pairingCalls,1);checks++; // No timer changes, automatic replay or replacement message.
    assert.equal(await cooldownPage.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth),true);checks++;
    await cooldownPage.goto(base+'/pair#token='+oldBootstrap);
    await cooldownPage.locator('#pairing').waitFor({state:'visible'});
    await cooldownPage.locator('#name').fill('QA phone');
    await cooldownPage.locator('#code').fill('123456');
    await cooldownPage.locator('#pair-button').click();
    await cooldownPage.waitForFunction(message=>document.getElementById('feedback').textContent===message,shortMessage);
    assert.equal(await cooldownPage.locator('#pair-button').isEnabled(),false);checks++;
    assert.equal(await cooldownPage.locator('#pair-button').textContent(),'Pair device');checks++;
    assert.equal(await cooldownPage.locator('#code-field').isVisible(),true);checks++; // Rejected QR reveals a usable code fallback.
    assert.equal(lastPairPayload.token,undefined);assert.equal(lastPairPayload.code,'123456');checks+=2;
    assert.equal(pairingCalls,2);checks++;
    pairingFailure=false;await cooldownPage.goto(base);
    await cooldownPage.locator('#pairing').waitFor({state:'visible'});
    await cooldownPage.locator('#name').fill('QA phone');await cooldownPage.locator('#code').fill('654321');
    await cooldownPage.locator('#pair-button').click();
    await cooldownPage.locator('#control').waitFor({state:'visible'});
    assert.equal(lastPairPayload.token,undefined);checks++;
    assert.equal(lastPairPayload.code,'654321');checks++;
    await cooldownContext.close();
    console.log('PASS minimal pairing feedback: short copy, retained name/code, Retry-After guard without countdown/replay, mandatory code on legacy QR');
    paired=false;accentColor='#123456';
    const accentContext=await browser.newContext({viewport:{width:390,height:844},colorScheme:'light'});
    const accentPage=await accentContext.newPage();await accentPage.clock.install();
    await accentPage.goto(base);await accentPage.locator('#pairing').waitFor({state:'visible'});
    const palette=()=>accentPage.evaluate(()=>({
      accent:document.documentElement.style.getPropertyValue('--accent'),
      button:getComputedStyle(document.getElementById('pair-button')).backgroundColor,
      text:getComputedStyle(document.getElementById('pair-button')).color
    }));
    assert.deepEqual(await palette(),{accent:'#123456',button:'rgb(18, 52, 86)',text:'rgb(255, 255, 255)'});checks++;
    await accentPage.locator('#name').fill('QA accent phone');await accentPage.locator('#code').fill('123456');
    const beforeAccentFeedback=await accentPage.locator('#feedback').textContent();
    accentColor='#FFCC00';await accentPage.clock.fastForward(4000);
    await accentPage.waitForFunction(()=>document.documentElement.style.getPropertyValue('--accent')==='#FFCC00');
    assert.deepEqual(await palette(),{accent:'#FFCC00',button:'rgb(255, 204, 0)',text:'rgb(0, 0, 0)'});checks++;
    assert.equal(await accentPage.locator('#code').inputValue(),'123456');checks++;
    assert.equal(await accentPage.locator('#feedback').textContent(),beforeAccentFeedback);checks++;
    assert.equal(await accentPage.locator('#control').isVisible(),false);checks++;
    await accentPage.locator('#pair-button').click();await accentPage.locator('#control').waitFor({state:'visible'});
    accentColor='#663399';await accentPage.clock.fastForward(4000);
    await accentPage.waitForFunction(()=>document.documentElement.style.getPropertyValue('--accent')==='#663399');
    assert.equal(await accentPage.locator('#profiles button').evaluate(button=>getComputedStyle(button).backgroundColor),'rgba(102, 51, 153, 0.14)');checks++;
    assert.equal(await accentPage.locator('.profile.active').evaluate(card=>getComputedStyle(card).borderColor),'rgb(102, 51, 153)');checks++;
    assert.equal(await accentPage.locator('.badge').evaluate(badge=>getComputedStyle(badge).backgroundColor),'rgba(102, 51, 153, 0.14)');checks++;
    await accentPage.keyboard.press('Tab');await accentPage.locator('#refresh').focus();
    assert.equal(await accentPage.locator('#refresh').evaluate(button=>getComputedStyle(button).outlineColor),'rgb(102, 51, 153)');checks++;
    await accentPage.emulateMedia({colorScheme:'dark'});
    assert.equal(await accentPage.locator('#profiles button').evaluate(button=>getComputedStyle(button).backgroundColor),'rgba(102, 51, 153, 0.14)');checks++;
    accentColor='#225588';
    await accentPage.evaluate(()=>document.dispatchEvent(new Event('visibilitychange')));
    await accentPage.waitForFunction(()=>document.documentElement.style.getPropertyValue('--accent')==='#225588');
    assert.equal((await palette()).accent,'#225588');checks++;
    assert.equal(await accentPage.locator('#control').isVisible(),true);checks++;
    accentColor='red; background:url(secret)';await accentPage.clock.fastForward(4000);
    await accentPage.locator('#refresh').click();
    assert.equal((await palette()).accent,'#225588');checks++;
    assert.equal(await accentPage.locator('#control').isVisible(),true);checks++;
    assert.equal(await accentPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);checks++;
    await accentContext.close();accentColor='#007A55';
    console.log('PASS Windows accent sync: initial/polling pairing color, authenticated updates, contrast, badge/focus, dark mode, safe input/feedback, invalid-color rejection');
    // Simulated address loss under a stable hostname origin. No real DNS or LAN configuration changes.
    const stableOrigin='http://displaycore-test.local:48721';
    const reconnectContext=await browser.newContext({viewport:{width:390,height:844}});
    const reconnectPage=await reconnectContext.newPage();await reconnectPage.clock.install();
    let offline=false;const requests=[];const beforePairs=pairingCalls;
    await reconnectPage.route(stableOrigin+'/**',async route=>{
      const req=route.request();requests.push({url:req.url(),method:req.method()});
      const url=new URL(req.url());
      if(offline&&url.pathname.startsWith('/api/'))return route.abort();
      if(url.pathname.startsWith('/api/')){
        const response=await route.fetch({url:base+url.pathname});
        return route.fulfill({response});
      }
      const file=url.pathname==='/'?'index.html':url.pathname.slice(1);
      return route.fulfill({path:path.join(assets,file),contentType:file.endsWith('.js')?'text/javascript':file.endsWith('.css')?'text/css':'text/html'});
    });
    paired=true;await reconnectPage.goto(stableOrigin);await reconnectPage.locator('#control').waitFor({state:'visible'});
    await reconnectPage.evaluate(()=>localStorage.setItem('displaycore-server','test-server'));
    offline=true;await reconnectPage.clock.fastForward(4000);
    await reconnectPage.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));
    assert.equal(await reconnectPage.locator('#control').isVisible(),true);checks++;
    assert.equal(await reconnectPage.locator('#profiles button').isDisabled(),true);checks++;
    offline=false;await reconnectPage.clock.fastForward(4000);
    await reconnectPage.waitForFunction(()=>document.getElementById('connection').textContent.includes('Connected'));
    assert.equal(await reconnectPage.locator('#profiles button').isEnabled(),true);checks++;
    assert.equal(await reconnectPage.evaluate(()=>localStorage.getItem('displaycore-server')),'test-server');checks++;
    assert.equal(new URL(reconnectPage.url()).origin,stableOrigin);checks++;
    assert.ok(requests.filter(r=>r.url.includes('/api/')).every(r=>new URL(r.url).origin===stableOrigin));checks++;
    assert.equal(pairingCalls,beforePairs);checks++;
    assert.ok(!requests.some(r=>r.method==='POST'));checks++;
    await reconnectContext.close();
    console.log('PASS stable-hostname reconnect: relative APIs, same origin/identity retained, automatic retry, no re-pair or numeric downgrade (simulated outage, not DHCP acceptance)');
    // Safari can reuse the QR tab: fragment-only navigation must load NEW material without a reload.
    paired=false;
    const qrContext=await browser.newContext({viewport:{width:390,height:844}});
    const qrPage=await qrContext.newPage();
    await qrPage.goto(base+'/pair#token='+oldBootstrap);await qrPage.locator('#pairing').waitFor({state:'visible'});
    await qrPage.locator('#name').fill('QR replacement phone');
    await qrPage.goto(base+'/pair#token='+testBootstrap);
    await qrPage.locator('#name').fill('QR replacement phone');await qrPage.locator('#code').fill('123456');
    await qrPage.locator('#pair-button').click();await qrPage.locator('#control').waitFor({state:'visible'});
    assert.equal(lastPairPayload.token,undefined);assert.equal(lastPairPayload.code,'123456');checks+=2;
    assert.equal(new URL(qrPage.url()).hash,'');checks++;
    await qrContext.close();
    console.log('PASS same-tab legacy QR: fragment scrubbed; name and code still required, token never submitted');
    paired=false;pairingDenied=true;
    const recoveryContext=await browser.newContext({viewport:{width:390,height:844}});
    const recoveryPage=await recoveryContext.newPage();
    await recoveryPage.goto(base+'/pair#token='+oldBootstrap);await recoveryPage.locator('#pairing').waitFor({state:'visible'});
    await recoveryPage.locator('#name').fill('Recovery phone');
    await recoveryPage.locator('#code').fill('123456');
    await recoveryPage.locator('#pair-button').click();
    await recoveryPage.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Pairing failed.'));
    assert.equal(await recoveryPage.locator('#code-field').isVisible(),true);checks++;
    assert.equal(await recoveryPage.locator('#name').inputValue(),'Recovery phone');checks++;
    assert.equal(await recoveryPage.locator('#use-code').count(),0);checks++;
    const rejectedCalls=pairingCalls;
    await recoveryPage.locator('#code').fill('');
    await recoveryPage.locator('#pair-form').evaluate(form=>form.dispatchEvent(new Event('submit',{cancelable:true,bubbles:true})));
    await recoveryPage.waitForFunction(()=>document.getElementById('feedback').textContent.includes('six-digit code'));
    assert.equal(pairingCalls,rejectedCalls);checks++; // No empty-code request or automatic rejected-token replay.
    pairingDenied=false;
    await recoveryPage.locator('#code').fill('654321');await recoveryPage.locator('#pair-button').click();
    await recoveryPage.locator('#control').waitFor({state:'visible'});
    assert.equal(lastPairPayload.token,undefined);assert.equal(lastPairPayload.code,'654321');checks+=2;
    paired=false;await recoveryPage.goto(base+'/pair#token='+testBootstrap);
    await recoveryPage.locator('#pairing').waitFor({state:'visible'});
    assert.equal(await recoveryPage.locator('#use-code').count(),0);checks++;
    assert.equal(await recoveryPage.locator('#code-field').isVisible(),true);checks++;
    await recoveryPage.locator('#name').fill('Code instead phone');await recoveryPage.locator('#code').fill('123456');
    await recoveryPage.locator('#pair-button').click();await recoveryPage.locator('#control').waitFor({state:'visible'});
    assert.equal(lastPairPayload.token,undefined);checks++;
    assert.equal(lastPairPayload.code,'123456');checks++;
    assert.equal(await recoveryPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);checks++;
    await recoveryContext.close();
    console.log('PASS rejected-code recovery: minimal message, name retained, fresh code retry, empty-code suppression and no token shortcut');
    paired=false;approvalRequired=true;
    const approvalContext=await browser.newContext({viewport:{width:390,height:844}});
    await approvalContext.routeWebSocket('**/api/v1/pair/echo',socket=>{
      echoSocket=socket;
      socket.onMessage(raw=>{
        const m=JSON.parse(raw);
        if(m.receipt){assert.equal(m.receipt,'r'.repeat(43));publishEcho();return;}
        echoInputs.push(m);assert.ok(m.progress>=0&&m.progress<=1);
        if(m.type==='reject'){approvalCancelled=true;publishEcho();return;}
        if(m.type==='approve'){
          assert.ok(echoSnapshot.active&&echoSnapshot.progress>=.93&&m.progress>=.93);
          phoneApproved=true;echoSnapshot={sequence:m.sequence,type:'approved',progress:1,active:false};
        }else echoSnapshot={sequence:m.sequence,type:m.type,progress:m.type==='move'?m.progress:0,active:m.type==='start'||m.type==='move'};
        publishEcho();
      });
    });
    const approvalPage=await approvalContext.newPage();
    async function beginEcho(){
      desktopApproved=false;approvalCancelled=false;paired=false;
      await approvalPage.goto(base+'/pair');await approvalPage.locator('#pairing').waitFor({state:'visible'});
      await approvalPage.locator('#name').fill('Slider phone');await approvalPage.locator('#code').fill('123456');await approvalPage.locator('#pair-button').click();
      await approvalPage.locator('#touch-echo').waitFor({state:'visible'});
      await approvalPage.waitForFunction(()=>document.getElementById('echo-handle').getAttribute('aria-disabled')==='false');
    }
    async function slide(value){
      const h=await approvalPage.locator('#echo-handle').boundingBox(),t=await approvalPage.locator('#echo-track').boundingBox();
      const x=h.x+h.width/2,y=h.y+h.height/2,travel=t.width-h.width-14;
      await approvalPage.mouse.move(x,y);await approvalPage.mouse.down();
      for(let i=1;i<=12;i++){await approvalPage.mouse.move(x+travel*value*i/12,y);await new Promise(resolve=>setTimeout(resolve,15));}
      await approvalPage.mouse.up();
    }
    async function pending(){
      await approvalPage.waitForFunction(()=>document.getElementById('echo-handle').getAttribute('aria-valuenow')==='0');
      await approvalPage.waitForFunction(()=>document.getElementById('echo-handle').getBoundingClientRect().left-document.getElementById('echo-track').getBoundingClientRect().left<8);
      assert.equal(phoneApproved,false);assert.equal(paired,false);checks+=2;
    }
    await beginEcho();
    assert.equal(await approvalPage.locator('canvas').count(),0);checks++;
    assert.equal(await approvalPage.locator('#echo-approve').count(),0);checks++;
    assert.equal(await approvalPage.locator('#pair-form').isVisible(),false);checks++;
    assert.equal(await approvalPage.locator('#echo-label').textContent(),'Slide to connect');checks++;
    assert.equal(await approvalPage.locator('#pair-heading').textContent(),'Slide to connect');checks++;
    assert.equal((await approvalPage.locator('footer').textContent()).includes('Mobile consent is not proof of identity.'),true);checks++;
    assert.equal((await approvalPage.locator('body').textContent()).includes('Touch Echo'),false);checks++;
    assert.equal(await approvalPage.locator('#echo-status').textContent(),'');checks++;
    for(const [width,height] of [...sizes,[568,320],[844,390]]){
      await approvalPage.setViewportSize({width,height});
      assert.equal(await approvalPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);checks++;
      const track=await approvalPage.locator('#echo-track').boundingBox(),handle=await approvalPage.locator('#echo-handle').boundingBox();
      assert.ok(track.width<=width&&track.height>=64&&handle.width>=44&&handle.height>=44);checks++;
      assert.ok(handle.x>=track.x&&handle.x+handle.width<=track.x+track.width);checks++;
      await slide(.5);await pending(); // Reset works across portrait/landscape widths.
    }
    await approvalPage.setViewportSize({width:320,height:568});
    await approvalPage.evaluate(()=>document.documentElement.style.fontSize='24px');
    assert.equal(await approvalPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);checks++;
    assert.equal(await approvalPage.locator('#echo-label').evaluate(el=>getComputedStyle(el).fontSize),'22.5px');checks++;
    const largeTrack=await approvalPage.locator('#echo-track').boundingBox(),largeHandle=await approvalPage.locator('#echo-handle').boundingBox();
    assert.ok(largeHandle.y>=largeTrack.y&&largeHandle.y+largeHandle.height<=largeTrack.y+largeTrack.height);checks++;
    await approvalPage.evaluate(()=>document.documentElement.style.fontSize='');
    await approvalPage.locator('#echo-track').click({position:{x:150,y:25}});await pending();
    await approvalPage.locator('#echo-handle').click();await pending();
    await slide(.01);await pending();await slide(.5);await pending();await slide(.90);await pending();
    await approvalPage.locator('#echo-handle').focus();
    for(const key of ['Enter','Space','End'])await approvalPage.keyboard.press(key);
    await pending();
    await approvalPage.evaluate(()=>document.getElementById('echo-handle').dispatchEvent(new KeyboardEvent('keydown',{code:'ArrowRight',repeat:true,bubbles:true,cancelable:true})));
    await pending();
    if(process.env.DISPLAYCORE_SLIDER_SCREENSHOT)await approvalPage.screenshot({path:process.env.DISPLAYCORE_SLIDER_SCREENSHOT,fullPage:true});
    await slide(.94);
    await approvalPage.waitForFunction(()=>document.getElementById('echo-track').classList.contains('approved'));
    assert.equal(await approvalPage.locator('#echo-label').textContent(),'✓ Request sent');checks++;
    assert.equal(await approvalPage.locator('#echo-handle').getAttribute('aria-valuetext'),'Request sent · Waiting for confirmation');checks++;
    assert.equal(await approvalPage.locator('#echo-handle').getAttribute('aria-disabled'),'true');checks++;
    assert.equal(await approvalPage.locator('#echo-status').textContent(),'Waiting for confirmation on your computer…');checks++;
    await approvalPage.waitForFunction(()=>getComputedStyle(document.getElementById('echo-track')).backgroundColor==='rgb(0, 122, 85)');
    assert.equal(await approvalPage.locator('#echo-track').evaluate(el=>getComputedStyle(el).backgroundColor),'rgb(0, 122, 85)');checks++;
    assert.equal(paired,false);checks++;
    assert.equal(echoInputs.filter(m=>m.type==='approve').length,1);checks++;
    await approvalPage.locator('#echo-track').click();await approvalPage.mouse.up();await approvalPage.keyboard.press('ArrowRight');
    assert.equal(echoInputs.filter(m=>m.type==='approve').length,1);checks++;
    if(process.env.DISPLAYCORE_SLIDER_APPROVED_SCREENSHOT)await approvalPage.screenshot({path:process.env.DISPLAYCORE_SLIDER_APPROVED_SCREENSHOT,fullPage:true});
    await approvalPage.locator('#retry').click();
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),true);checks++;
    assert.equal(paired,false);checks++;
    desktopApproved=true;publishEcho();await approvalPage.locator('#control').waitFor({state:'visible'});
    assert.equal(paired,true);checks++;
    await beginEcho();await slide(1);
    await approvalPage.waitForFunction(()=>document.getElementById('echo-track').classList.contains('approved'));
    approvalCancelled=true;publishEcho();
    await approvalPage.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Pairing rejected or ended.'));
    assert.equal(await approvalPage.locator('#control').isVisible(),false);checks++;
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    assert.equal(await approvalPage.locator('#pair-form').isVisible(),true);checks++;
    assert.equal(paired,false);checks++;
    approvalExpiresIn=1000;await beginEcho();
    await approvalPage.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Pairing expired.'));
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    approvalExpiresIn=60000;await beginEcho();await approvalPage.locator('#echo-reject').click();
    await approvalPage.waitForFunction(()=>document.getElementById('feedback').textContent==='Pairing cancelled.');
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    await beginEcho();await approvalPage.evaluate(()=>{location.hash='token='+ 'x'.repeat(43);});
    await approvalPage.locator('#touch-echo').waitFor({state:'hidden'});
    assert.equal(await approvalPage.locator('#control').isVisible(),false);checks++;
    await beginEcho();await approvalPage.emulateMedia({colorScheme:'dark',reducedMotion:'reduce'});
    assert.equal(await approvalPage.locator('#echo-handle').evaluate(el=>getComputedStyle(el).transitionDuration),'0s');checks++;
    await approvalPage.locator('#echo-handle').focus();
    for(let i=0;i<9;i++)await approvalPage.keyboard.press('ArrowRight');
    assert.equal(phoneApproved,false);checks++;
    await approvalPage.keyboard.press('ArrowRight');
    await approvalPage.waitForFunction(()=>document.getElementById('echo-track').classList.contains('approved'));
    assert.equal(echoInputs.filter(m=>m.type==='approve').length,1);checks++;
    assert.equal(paired,false);checks++;
    await approvalPage.locator('#echo-reject').click();
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    echoDelay=120;await beginEcho();await slide(1);
    await approvalPage.waitForFunction(()=>document.getElementById('echo-track').classList.contains('approved'));
    assert.equal(paired,false);checks++;
    assert.equal(echoInputs.filter(m=>m.type==='approve').length,1);checks++;
    desktopApproved=true;publishEcho();await approvalPage.locator('#control').waitFor({state:'visible'});
    assert.equal(paired,true);checks++;
    echoDelay=0;await beginEcho();await slide(1);
    await approvalPage.waitForFunction(()=>document.getElementById('echo-track').classList.contains('approved'));echoSocket.close();
    await approvalPage.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Pairing ended.'));
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    assert.equal(paired,false);checks++;
    await beginEcho();await approvalPage.evaluate(()=>{Object.defineProperty(document,'hidden',{configurable:true,get:()=>true});document.dispatchEvent(new Event('visibilitychange'));});
    await approvalPage.waitForFunction(()=>document.getElementById('feedback').textContent.startsWith('Pairing cancelled.'));
    assert.equal(await approvalPage.locator('#touch-echo').isVisible(),false);checks++;
    await approvalContext.close();
    console.log('PASS Slide to connect: handle-only drag, tap/tiny/partial reset, one completion, Request sent, desktop confirmation, responsive portrait/landscape, deliberate keyboard alternative, rejection/expiry/disconnect cleanup.');
    // Presentation-only fixtures. No real devices, profiles or credentials are used.
    paired=true;approvalRequired=false;accentColor='#007A55';
    const snapshotDirectory=process.env.DISPLAYCORE_UI_SNAPSHOTS;
    if(snapshotDirectory)fs.mkdirSync(snapshotDirectory,{recursive:true});
    for(const [width,height] of sizes){
      const context=await browser.newContext({viewport:{width,height},colorScheme:'light'});
      const page=await context.newPage();
      let empty=false;
      await page.route('**/api/v1/state',route=>route.fulfill({json:{
        serverId:'test-server',currentProfile:'Work',accentColor,
        profiles:empty?[]:['Work','Gaming','Presentation','Development','Movie Night'].map((name,i)=>({
          id:String(i),name,displayCount:i===4?1:2,current:i===0
        }))
      }}));
      await page.goto(base);await page.locator('#control').waitFor({state:'visible'});
      assert.equal(await page.locator('#address').textContent(),base);checks++;
      assert.equal(await page.locator('#connection-card').evaluate(card=>card.classList.contains('connected')),true);checks++;
      assert.equal(await page.locator('.profile-icon').count(),5);checks++;
      assert.equal(await page.locator('#logout').textContent(),'Disconnect & unpair');checks++;
      assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);checks++;
      if(snapshotDirectory)await page.screenshot({path:path.join(snapshotDirectory,'client-light-'+width+'.png'),fullPage:true});
      await page.locator('#theme').click();
      assert.equal(await page.locator('body').evaluate(body=>getComputedStyle(body).backgroundColor),'rgb(24, 24, 23)');checks++;
      assert.equal(await page.locator('#theme').getAttribute('aria-pressed'),'true');checks++;
      await page.reload();await page.locator('#control').waitFor({state:'visible'});
      assert.equal(await page.locator('body').evaluate(body=>getComputedStyle(body).backgroundColor),'rgb(24, 24, 23)');checks++;
      assert.equal(await page.locator('#theme').getAttribute('aria-label'),'Switch to light mode');checks++;
      if(snapshotDirectory)await page.screenshot({path:path.join(snapshotDirectory,'client-dark-'+width+'.png'),fullPage:true});
      await page.locator('#theme').click();await page.emulateMedia({colorScheme:'dark'});
      assert.equal(await page.locator('body').evaluate(body=>getComputedStyle(body).backgroundColor),'rgb(247, 245, 240)');checks++;
      assert.equal(await page.locator('#theme').getAttribute('aria-label'),'Switch to dark mode');checks++;
      await page.evaluate(()=>{localStorage.removeItem('displaycore-theme');delete document.documentElement.dataset.theme;});
      await page.reload();await page.locator('#control').waitFor({state:'visible'});
      assert.equal(await page.locator('body').evaluate(body=>getComputedStyle(body).backgroundColor),'rgb(24, 24, 23)');checks++;
      assert.equal(await page.locator('#theme').getAttribute('aria-label'),'Switch to light mode');checks++;
      if(width===390){
        await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:undefined}));
        await page.locator('#copy-address').click();
        assert.equal(await page.evaluate(()=>getSelection().toString()),base);checks++;
        assert.match(await page.locator('#feedback').textContent(),/Select and copy/);checks++;
      }
      empty=true;await page.locator('#refresh').click();await page.locator('.empty-profiles').waitFor();
      assert.match(await page.locator('.empty-profiles').textContent(),/Create one.*PC/);checks++;
      assert.equal(await page.locator('#profiles button').count(),0);checks++;
      await context.close();
    }
    console.log('PASS Step 7 presentation: compact light/dark cards, actual-origin address, safe profile icons, persistent local theme, explicit preference over system theme, empty state; 320–430px.');
    console.log(`PASS ${checks} browser assertions; Chromium emulation only, not physical iPhone/Android validation.`);
  }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
