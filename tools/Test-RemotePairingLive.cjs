'use strict';
// Opt-in synthetic server acceptance. Bootstrap travels over stdin, never command arguments/logs or a saved file.
const assert=require('node:assert/strict');
const {chromium}=require('playwright');
let stage='startup';
(async()=>{
  let input='';for await(const chunk of process.stdin)input+=chunk;
  const data=JSON.parse(input);
  assert.match(data.code,/^[0-9]{6}$/);
  assert.equal(new URL(data.url).hash,'');
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try{
    const context=await browser.newContext({viewport:{width:390,height:844}});
    // An old HTTPS Secure cookie must not block or authenticate the new HTTP pairing.
    await context.addCookies([{name:'dc_remote',value:'invalid-legacy-test-cookie',domain:new URL(data.url).hostname,
      path:'/api/v1',secure:true,httpOnly:true,sameSite:'Strict'}]);
    const page=await context.newPage();
    const previous=new URL(data.url);previous.hash='token='+('s'.repeat(43));
    stage='initial page';
    await page.goto(previous.toString());await page.locator('#pairing').waitFor({state:'visible'});
    stage='same-tab QR intake';
    await page.goto(data.url); // Same-tab, same-path QR replacement; only the fragment changes.
    await page.waitForFunction(()=>location.hash==='');
    assert.equal(new URL(page.url()).hash,'');
    stage='pair response';
    await page.locator('#name').fill('Synthetic phone');
    assert.equal(await page.locator('#code-field').isVisible(),true);
    await page.locator('#code').fill(data.code);
    await page.locator('#pair-button').click();
    await page.locator('#touch-echo').waitFor({state:'visible'});
    await page.waitForFunction(()=>document.getElementById('echo-handle').getAttribute('aria-disabled')==='false');
    const handle=await page.locator('#echo-handle').boundingBox(),track=await page.locator('#echo-track').boundingBox();
    await page.mouse.move(handle.x+handle.width/2,handle.y+handle.height/2);await page.mouse.down();
    await page.mouse.move(handle.x+handle.width/2+track.width-handle.width-14,handle.y+handle.height/2,{steps:12});await page.mouse.up();
    await page.locator('#control').waitFor({state:'visible',timeout:7000});
    stage='paired state';
    assert.ok((await page.locator('#connection').textContent()).includes('Connected'));
    assert.equal(await page.locator('#profiles article').count(),1);
    const cookies=await context.cookies();
    stage='cookie scope';
    const credential=cookies.find(c=>c.name==='dc_remote_lan');
    assert.ok(credential&&!credential.secure&&credential.httpOnly&&credential.sameSite==='Strict');
    assert.equal(credential.domain,new URL(data.url).hostname);
    assert.equal(credential.path,'/api/v1');
    stage='reload';
    await page.reload();await page.locator('#control').waitFor({state:'visible',timeout:7000});
    assert.ok((await page.locator('#connection').textContent()).includes('Connected'));
    await context.close();
    console.log('PASS live hostname same-tab QR pairing, host-only cookie, profiles and reload (synthetic server, Chromium).');
  }finally{await browser.close();}
})().catch(()=>{console.error('FAIL live pairing at '+stage+'; secret-bearing inputs and browser errors suppressed.');process.exitCode=1;});
