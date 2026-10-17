'use strict';
// The slider expresses consent for one pending receipt/lease, never identity proof.
window.TouchEcho=(()=>{
  const threshold=.93;
  let cancelCurrent;
  function cancel(){if(cancelCurrent)cancelCurrent();}
  function pair(data,{request,isCurrent}){
    cancel();
    return new Promise((resolve,reject)=>{
      const deadline=Math.min(Date.now()+60000,Date.parse(data.expiresAt));
      if(!/^[A-Za-z0-9_-]{43}$/.test(data.receipt||'')||!Number.isFinite(deadline)||deadline<=Date.now()){
        reject(new Error('Pairing expired. Get a new code on your PC.'));return;
      }
      const el=id=>document.getElementById(id),track=el('echo-track'),handle=el('echo-handle'),label=el('echo-label'),hint=el('echo-status');
      const ws=new WebSocket(new URL('/api/v1/pair/echo',location.href).href.replace(/^http/,'ws'));
      let sequence=0,settled=false,claiming=false,initialized=false,committed=false,approved=false,dragging=false,pointer=null;
      let progress=0,grabX=0,travel=0,pendingMove=null,moveTimer,expiryTimer,lastSent=0;
      const listeners=[];
      function listen(target,event,handler,options){target.addEventListener(event,handler,options);listeners.push(()=>target.removeEventListener(event,handler,options));}
      function display(value){
        progress=Math.max(0,Math.min(1,value));
        track.style.setProperty('--slide',progress);track.style.setProperty('--travel',Math.max(0,track.clientWidth-handle.offsetWidth-12)+'px');
        handle.setAttribute('aria-valuenow',String(Math.round(progress*100)));
        handle.setAttribute('aria-valuetext',approved?'Request sent · Waiting for confirmation':Math.round(progress*100)+'% · Pending');
      }
      function cleanup(){
        listeners.forEach(remove=>remove());clearTimeout(moveTimer);clearTimeout(expiryTimer);pendingMove=null;dragging=false;
        ws.onopen=ws.onmessage=ws.onerror=ws.onclose=null;ws.close();
        handle.setAttribute('aria-disabled','true');track.classList.remove('approved','dragging');
        approved=false;display(0);label.textContent='Slide to connect';
        el('pair-heading').textContent='Pair this device';
        el('touch-echo').hidden=true;el('pair-form').hidden=false;el('pair-help').hidden=false;el('approval-hint').hidden=false;
        if(cancelCurrent===abort)cancelCurrent=undefined;
      }
      function fail(message){if(settled)return;settled=true;cleanup();reject(new Error(message));}
      function abort(){fail('Pairing cancelled. Get a new code on your PC.');}
      cancelCurrent=abort;
      function send(type,value=progress){
        if(settled||!isCurrent()||ws.readyState!==WebSocket.OPEN||ws.bufferedAmount>4096){fail('Connection lost. Pair again.');return false;}
        ws.send(JSON.stringify({type,sequence:++sequence,progress:value}));lastSent=performance.now();return true;
      }
      function flushMove(){clearTimeout(moveTimer);moveTimer=undefined;if(pendingMove!==null){const p=pendingMove;pendingMove=null;send('move',p);}}
      function start(){
        if(!initialized||committed||dragging)return false;
        dragging=true;track.classList.add('dragging');display(0);return send('start',0);
      }
      function complete(){
        if(committed||!dragging||progress<threshold)return;
        flushMove();committed=true;dragging=false;track.classList.remove('dragging');
        handle.setAttribute('aria-disabled','true');
        send('approve',progress);display(1);hint.textContent='Sending request…';
      }
      function move(value){
        if(!dragging||committed)return;display(value);pendingMove=progress;
        if(progress>=threshold){complete();return;}
        if(!moveTimer)moveTimer=setTimeout(flushMove,Math.max(0,34-(performance.now()-lastSent)));
      }
      function reset(type='end'){
        if(!dragging||committed)return;
        flushMove();send(type);dragging=false;track.classList.remove('dragging');display(0);
      }
      listen(handle,'pointerdown',e=>{
        // A returning handle cannot start halfway along the track. Wait for the
        // short reset transition, so rapid re-grabs cannot shorten the gesture.
        const offset=handle.getBoundingClientRect().left-track.getBoundingClientRect().left;
        if(pointer!==null||e.button!==0||offset>9||!start())return;
        e.preventDefault();pointer=e.pointerId;grabX=e.clientX;travel=Math.max(1,track.clientWidth-handle.offsetWidth-12);handle.setPointerCapture(pointer);
      });
      listen(handle,'pointermove',e=>{if(e.pointerId===pointer&&dragging){e.preventDefault();move((e.clientX-grabX)/travel);}});
      listen(handle,'pointerup',e=>{if(e.pointerId===pointer){if(dragging)move((e.clientX-grabX)/travel);reset();pointer=null;}});
      listen(handle,'pointercancel',e=>{if(e.pointerId===pointer){reset('cancel');pointer=null;}});
      listen(handle,'lostpointercapture',()=>{reset('cancel');pointer=null;});
      // Accessible deliberate alternative: ten distinct right-arrow presses.
      // Click, Enter, Space, End and auto-repeat never complete approval.
      listen(handle,'keydown',e=>{
        if(['ArrowRight','ArrowLeft','Home','Escape','End','Enter','Space'].includes(e.code))e.preventDefault();
        if(e.repeat||committed)return;
        if(e.code==='ArrowRight'){if(!dragging&&!start())return;move(Math.min(1,progress+.1));}
        else if(e.code==='ArrowLeft'&&dragging)move(Math.max(0,progress-.1));
        else if(e.code==='Home'||e.code==='Escape')reset('cancel');
      });
      listen(handle,'blur',()=>reset('cancel'));
      listen(el('echo-reject'),'click',()=>{send('reject');fail('Pairing cancelled.');});
      listen(document,'visibilitychange',()=>{if(document.hidden){if(ws.readyState===WebSocket.OPEN)send('reject');fail('Pairing cancelled. Pair again when ready.');}});
      listen(window,'pagehide',()=>{if(ws.readyState===WebSocket.OPEN)send('reject');abort();});
      listen(window,'resize',()=>{if(dragging)reset('cancel');display(progress);});
      ws.onopen=()=>{if(!isCurrent()){abort();return;}ws.send(JSON.stringify({receipt:data.receipt}));};
      ws.onmessage=async event=>{
        if(settled||!isCurrent()){abort();return;}
        let message;try{message=JSON.parse(event.data);}catch{fail('Connection lost. Pair again.');return;}
        if(message.type==='closed'){if(!claiming)fail('Pairing rejected or ended. Get a new code on your PC.');return;}
        if(message.type!=='state'||!message.state)return;
        initialized=true;const state=message.state;
        handle.setAttribute('aria-disabled',String(committed||state.mobileApproved===true));
        if(state.mobileApproved){approved=true;committed=true;track.classList.add('approved');label.textContent='✓ Request sent';display(1);hint.textContent='Waiting for confirmation on your computer…';}
        else if(!committed)hint.textContent='';
        if(state.desktopApproved&&state.mobileApproved&&!claiming){
          claiming=true;
          try{
            const result=await request('pair/claim',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({receipt:data.receipt})});
            if(!result.serverId||!isCurrent())throw new Error('Pairing ended. Get a new code on your PC.');
            if(!settled){settled=true;cleanup();resolve(result);}
          }catch(error){fail(error.message);}
        }
      };
      ws.onerror=()=>{if(!claiming)fail('Connection lost. Pair again.');};
      ws.onclose=()=>{if(!claiming)fail('Pairing ended. Get a new code on your PC.');};
      expiryTimer=setTimeout(()=>fail('Pairing expired. Get a new code on your PC.'),Math.max(1,deadline-Date.now()));
      handle.setAttribute('aria-disabled','true');hint.textContent='Connecting…';
      el('echo-server').textContent=el('server').textContent.replace(/^Connected to /,'');
      el('pair-heading').textContent='Slide to connect';
      el('pair-form').hidden=true;el('pair-help').hidden=true;el('approval-hint').hidden=true;el('touch-echo').hidden=false;
      el('feedback').textContent='';display(0);
    });
  }
  return{pair,cancel};
})();
