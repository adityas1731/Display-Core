'use strict';
// Two isolated Chromium clients against a synthetic HTTP backend; never touches Windows profiles.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),http=require('node:http');
const {chromium}=require('playwright');
const assets=path.resolve(__dirname,'../src/DisplayCore.Remote/Web');
const web=require('./RemoteWebFixture.cjs')(assets);
let current='one',busy=false,outcome='success',outage=false,readError=0,stateDelay=0,applyDelay=900;
const paired={a:true,b:true};let checks=0;const times={};
const server=http.createServer(async(req,res)=>{
  const url=new URL(req.url,'http://localhost'),client=/qa-client=([ab])/.exec(req.headers.cookie||'')?.[1];
  const json=(status,data)=>{res.writeHead(status,{'Content-Type':'application/json'});res.end(JSON.stringify(data));};
  if(url.pathname.startsWith('/api/')){
    if(outage){req.socket.destroy();return;}
    if(url.pathname.endsWith('/public/info'))return json(200,{name:'QA PC',serverId:'qa-server',accentColor:'#007A55'});
    if(!paired[client])return json(401,{error:'authentication_required'});
    if(url.pathname.endsWith('/me'))return json(200,{serverId:'qa-server',csrfToken:'qa-csrf'});
    if(url.pathname.endsWith('/state')){
      times[client+'Read']=Date.now();
      if(busy)return json(409,{error:'busy'});
      if(readError)return json(readError,{error:'request_failed'});
      await new Promise(r=>setTimeout(r,stateDelay));
      return json(200,{serverId:'qa-server',currentProfile:current,profiles:['one','two'].map(id=>({id,name:id,displayCount:1,current:id===current}))});
    }
    if(url.pathname.endsWith('/apply')){
      assert.equal(req.headers['x-displaycore-csrf'],'qa-csrf');times.request=Date.now();busy=true;
      await new Promise(r=>setTimeout(r,applyDelay));busy=false;times.backendEnd=Date.now();
      if(outcome==='success')current=url.pathname.split('/')[4];
      times.response=Date.now();return json(outcome==='success'?200:422,{status:outcome,succeeded:outcome==='success'});
    }
    if(url.pathname.endsWith('/logout')){paired[client]=false;return json(200,{status:'logged_out'});}
    return json(404,{error:'not_found'});
  }
  const file=url.pathname==='/'?'index.html':url.pathname.slice(1);
  if(!['index.html','app.js','app.css','touch-echo.js'].includes(file))return json(404,{});
  res.setHeader('Content-Type',file.endsWith('.js')?'text/javascript':file.endsWith('.css')?'text/css':'text/html');
  res.end(web.get(file));
});
(async()=>{
  await new Promise(r=>server.listen(0,'127.0.0.1',r));const base='http://127.0.0.1:'+server.address().port;
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try{
    const contexts=await Promise.all(['a','b'].map(async client=>{
      const c=await browser.newContext();await c.addCookies([{name:'qa-client',value:client,url:base}]);return c;
    }));
    const [a,b]=await Promise.all(contexts.map(c=>c.newPage()));
    for(const page of [a,b]){
      await page.goto(base);await page.locator('#control').waitFor({state:'visible'});
      await page.evaluate(()=>{
        window.qa={reconnects:0,loadingCleared:0,currentAt:0};
        new MutationObserver(()=>{
          if(document.getElementById('connection').textContent.includes('Reconnecting'))window.qa.reconnects++;
          if(window.qa.applying&&!Array.from(document.querySelectorAll('#profiles button')).some(b=>b.textContent==='Applying…')&&!window.qa.loadingCleared)window.qa.loadingCleared=Date.now();
          if(document.getElementById('current').textContent==='two'&&!window.qa.currentAt)window.qa.currentAt=Date.now();
        }).observe(document.body,{subtree:true,childList:true,characterData:true,attributes:true});
      });
    }
    if(process.env.DISPLAYCORE_REPRO_BASELINE==='1'){
      busy=true;await b.locator('#refresh').click();await b.waitForTimeout(200);
      console.log('Baseline HTTP 409 state read:',await b.locator('#connection').textContent());
      assert.match(await b.locator('#connection').textContent(),/Connected/,'Busy must not mean disconnected');return;
    }
    // Deterministically exercise a passive read while the other client's transaction is running.
    stateDelay=200;await a.evaluate(()=>{window.qa.click=Date.now();window.qa.applying=true;document.querySelector('#profiles button').click();});
    await a.waitForFunction(()=>document.querySelector('#profiles button')?.textContent==='Applying…');checks++;
    await b.locator('#refresh').click();await b.waitForFunction(()=>document.getElementById('feedback').textContent.includes('Updating'));
    assert.match(await b.locator('#connection').textContent(),/Connected/);checks++;
    await a.waitForFunction(()=>document.getElementById('current').textContent==='two');
    await b.waitForFunction(()=>document.getElementById('current').textContent==='two');checks+=2;
    const qa=await a.evaluate(()=>window.qa),qb=await b.evaluate(()=>window.qa);
    assert.equal(qb.reconnects,0);checks++;
    assert.ok(qa.loadingCleared-times.response<100);checks++;
    assert.ok(times.aRead-times.response<100);checks++;
    assert.ok(qa.currentAt-times.response<500);checks++;
    assert.ok(qb.currentAt-times.backendEnd<2000);checks++;
    console.log('Synthetic timing ms:',JSON.stringify({clickToRequest:times.request-qa.click,requestDuration:times.response-times.request,backendTransaction:times.backendEnd-times.request,responseToLoadingClear:qa.loadingCleared-times.response,responseToInitiatorState:qa.currentAt-times.response,backendToSecondClientState:qb.currentAt-times.backendEnd}));
    stateDelay=0;
    for(const result of ['validation_rejected','apply_failed','rollback_succeeded','rollback_failed']){
      outcome=result;await a.locator('#profiles button').click();
      await a.waitForFunction(()=>document.querySelector('#profiles button')?.textContent==='Applying…');
      await b.locator('#refresh').click();await b.waitForFunction(()=>document.getElementById('feedback').textContent.includes('Updating'));
      assert.match(await b.locator('#connection').textContent(),/Connected/);checks++;
      await a.waitForFunction(()=>document.querySelector('#profiles button')?.textContent==='Apply');
      assert.equal(await a.locator('#current').textContent(),'two');checks++;
      assert.equal((await b.evaluate(()=>window.qa)).reconnects,0);checks++;
    }
    // Transient HTTP errors are not connectivity loss; authorization failures are not reconnect loops.
    for(const code of [409,429,500]){
      readError=code;await b.locator('#refresh').click();await b.waitForTimeout(100);
      assert.match(await b.locator('#connection').textContent(),/Connected/);checks++;
    }
    readError=0;
    outage=true;await b.locator('#refresh').click();await b.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));checks++;
    outage=false;await b.waitForFunction(()=>document.getElementById('connection').textContent.includes('Connected'));checks++;
    assert.equal(await b.locator('#current').textContent(),'two');checks++;
    readError=503;await b.locator('#refresh').click();
    await b.waitForFunction(()=>document.getElementById('connection').textContent.includes('Reconnecting'));checks++;
    readError=0;await b.waitForFunction(()=>document.getElementById('connection').textContent.includes('Connected'));checks++;
    // Visibility return must refresh now, not wait for the interval. Duplicate events coalesce.
    await b.evaluate(()=>{Object.defineProperty(document,'hidden',{configurable:true,get:()=>true});document.dispatchEvent(new Event('visibilitychange'));});
    current='one';const visibilityAt=Date.now();
    await b.evaluate(()=>{Object.defineProperty(document,'hidden',{configurable:true,get:()=>false});for(let i=0;i<3;i++)document.dispatchEvent(new Event('visibilitychange'));});
    await b.waitForFunction(()=>document.getElementById('current').textContent==='one');
    assert.ok(times.bRead-visibilityAt<300);checks++;
    await a.locator('#logout').click();await a.locator('#pairing').waitFor({state:'visible'});
    await b.locator('#refresh').click();assert.equal(await b.locator('#control').isVisible(),true);checks++;
    paired.a=true;await a.reload();await a.locator('#control').waitFor({state:'visible'});
    paired.b=false;await b.locator('#refresh').click();await b.locator('#pairing').waitFor({state:'visible'});
    await a.locator('#refresh').click();assert.equal(await a.locator('#control').isVisible(),true);checks++;
    paired.b=true;await b.reload();await b.locator('#control').waitFor({state:'visible'});
    readError=403;await b.locator('#refresh').click();await b.locator('#pairing').waitFor({state:'visible'});
    assert.doesNotMatch(await b.locator('#connection').textContent(),/Reconnecting/);checks++;
    // An in-flight passive read must not swallow an Apply click or clear its loading early.
    readError=0;outcome='success';stateDelay=600;applyDelay=400;
    await a.evaluate(()=>{window.qa={reconnects:0};new MutationObserver(()=>{if(document.getElementById('connection').textContent.includes('Reconnecting'))window.qa.reconnects++;}).observe(document.getElementById('connection'),{subtree:true,childList:true,characterData:true});});
    const beforeRequest=times.request;
    await a.locator('#refresh').click();await a.waitForTimeout(30);
    await a.locator('#profiles button').click();
    await a.waitForFunction(()=>document.querySelector('#profiles button')?.textContent==='Applying…');checks++;
    assert.ok(times.request>beforeRequest);checks++;
    await a.waitForFunction(()=>document.querySelector('#profiles button')?.textContent==='Apply');
    assert.doesNotMatch(await a.locator('#feedback').textContent(),/Applying/);checks++;
    await a.waitForFunction(()=>document.getElementById('current').textContent==='two');checks++;
    assert.equal((await a.evaluate(()=>window.qa)).reconnects,0);checks++;
    console.log(`PASS ${checks} multi-client browser assertions; synthetic backend, not physical acceptance.`);
  }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
