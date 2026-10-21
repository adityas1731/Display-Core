'use strict';
// Embedded into the initial document with a CSP hash. It does not depend on downloaded scripts.
setTimeout(()=>{
  const error=document.getElementById('startup-error');
  if(!document.documentElement.dataset.ready&&error)error.hidden=false;
},5000);
