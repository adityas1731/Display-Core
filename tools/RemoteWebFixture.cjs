'use strict';
// Mirrors immutable asset composition, not routing/authentication. C# tests separately verify
// the actual embedded HTML, exact byte length and CSP hashes emitted by RemoteServer.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
module.exports=function remoteWebFixture(input){
  const files=input instanceof Map?new Map(input):new Map(['index.html','app.css','app.js','touch-echo.js','startup.js']
    .map(name=>[name,fs.readFileSync(path.join(input,name))]));
  const text=name=>files.get(name).toString('utf8').replace(/\r\n?/g,'\n');
  const hash=value=>"'sha256-"+crypto.createHash('sha256').update(value).digest('base64')+"'";
  const css=text('app.css'),startup=files.has('startup.js')?text('startup.js'):null;
  if(startup!==null)files.set('index.html',Buffer.from(text('index.html')
    .replace('<link rel="stylesheet" href="/app.css">','<style>'+css+'</style>')
    .replace('<script src="/startup.js"></script>','<script>'+startup+'</script>')));
  return {get:name=>files.get(name),csp:host=>"default-src 'self'; script-src 'self'"+(startup===null?'':' '+hash(startup))+
    "; style-src 'self'"+(startup===null?'':' '+hash(css))+"; img-src 'self' data:; connect-src 'self' ws://"+host+
    "; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'"};
};
