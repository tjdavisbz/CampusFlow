const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require(process.env.CAMPUSFLOW_PLAYWRIGHT_PATH||'playwright');
const root=path.resolve(__dirname,'../..'),pageRoot=path.join(root,'src/CampusFlow.Web/Pages/Admin/Housing');
let markup=fs.readFileSync(path.join(pageRoot,'Assignments.cshtml'),'utf8').replace(/@if \(Model.CanApplyToElements\)\s*\{([\s\S]*?)\}\s*else\s*\{[\s\S]*?\}/g,'$1').replace(/@if \(Model.CanApplyToElements\)\s*\{([\s\S]*?)\}/g,'$1').replace('@Html.AntiForgeryToken()','<input name="__RequestVerificationToken" value="test" type="hidden">').replace('@Model.EnvironmentName','NON-PRODUCTION').split('\n').filter(x=>!x.trimStart().startsWith('@')).join('\n');
const script=fs.readFileSync(path.join(pageRoot,'Assignments.js'),'utf8'),css=fs.readFileSync(path.join(pageRoot,'Assignments.css'),'utf8'),bootstrap=fs.readFileSync(path.join(root,'src/CampusFlow.Web/wwwroot/libs/bootstrap/css/bootstrap.min.css'),'utf8');
const initialRooms=[{id:1,building:'Bridges Hall',name:'101',capacity:2,occupants:[{studentUid:10,name:'First Student',rate:'Standard',intentionalSingle:false,notes:''}]},{id:2,building:'Commuter',name:'1',capacity:10,occupants:[{studentUid:20,name:'Other Student',rate:'Standard',intentionalSingle:false,notes:''}]}];
(async()=>{
 const browser=await chromium.launch({headless:true,executablePath:'/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'});let passed=0;
 try{for(const mode of ['success','failure','retry','cancel','busy','return','status-failure'])for(const width of [390,1440]){
  const page=await browser.newPage({viewport:{width,height:1000}}),calls=[],errors=[];let polls=0,previewed=false,confirmed=false;
  let state={id:'draft',periodId:2,revision:'revision',refreshedAt:'2026-12-13T12:00:00Z',rooms:structuredClone(initialRooms),baselineRooms:structuredClone(initialRooms),applyStatus:'Needs review',recoveryAvailable:true,studentSends:[]};
  const retryInput={periodId:2,studentUid:10,roomId:1,rate:'Standard',intentionalSingle:true,notes:'Retry snapshot'};
  if(mode==='retry')state.studentSends=[{studentUid:10,studentName:'First Student',status:'Failed',message:'Connection interrupted',input:retryInput}];
  if(mode==='busy'||mode==='return')state={...state,applyStatus:'Running',recoveryAvailable:false,recoveryJobStatus:'Running',recoveryJobMode:'single',recoveryJobId:'dispatch'};
  page.on('pageerror',e=>errors.push(e.message));await page.addInitScript(()=>{const original=setTimeout;window.setTimeout=(fn,ms,...args)=>original(fn,ms===3000?15:ms,...args);});
  await page.route('http://housing.test/**',async route=>{
   const req=route.request(),handler=new URL(req.url()).searchParams.get('handler');
   if(req.isNavigationRequest())return route.fulfill({contentType:'text/html',body:'<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><style>'+bootstrap+'body{font:16px system-ui;margin:16px}button,input,select{font:inherit}'+css+'</style>'+markup});
   calls.push({handler,method:req.method()});
   if(handler==='Periods')return route.fulfill({json:[{id:2,name:'Spring 2027'}]});
   if(handler==='Setup')return route.fulfill({json:{periodId:2,missingCommuterRooms:[]}});
   if(handler==='Draft')return route.fulfill({json:state});
   if(handler==='StudentPreview'){
    const data=req.postDataJSON();assert.equal(data.studentUid,10);assert.equal(data.roomId,1);assert.equal(data.confirmed,false);assert.equal(data.intentionalSingle,true);assert.equal(data.notes,mode==='retry'?'Retry snapshot':'Selected student note');previewed=true;
    return route.fulfill({json:{studentName:'First Student',room:'Bridges Hall / 101',charges:4625,reviewVersion:'bound-fees'}});
   }
   if(handler==='Apply'){
    assert(previewed&&confirmed);const data=req.postDataJSON();assert.equal(data.studentUid,10);assert.equal(data.singleReviewVersion,'bound-fees');assert.equal(data.confirmed,true);
    state={...state,applyStatus:'Running',recoveryAvailable:false,recoveryJobMode:'single',recoveryJobId:'dispatch',recoveryJobStatus:'Queued'};
    return route.fulfill({json:{jobId:'job',dispatchId:'dispatch',mode:'single',state}});
   }
   if(handler==='RecoveryStatus'){
    if(mode==='busy')return route.fulfill({json:{pending:true,state:{...state,rooms:[],baselineRooms:[],progressTotal:3,progressCompleted:1}}});
    if(mode==='status-failure')return route.fulfill({status:503,json:{error:{message:'Unavailable'}}});
    polls++;const done=polls>1;
    state={...state,progressTotal:3,progressCompleted:done&&mode!=='failure'?3:1,progressPercent:done&&mode!=='failure'?100:33,singleSendStudentUid:10,
     recoveryJobStatus:done?(mode==='failure'?'Failed':'Completed'):'Running',applyStatus:done?'Needs review':'Running',recoveryAvailable:done,
     currentStep:done?'Assignment and housing charges verified':'Sending room assignment',recoveryJobMessage:mode==='failure'?'This student could not be completed. Other saved assignments are retained.':'Sent',
     failedWork:done&&mode==='failure'?[{studentUid:10,studentName:'First Student',stage:'Sending room assignment',message:'Connection failed'}]:[]};
    if(done){state.studentSends=[{studentUid:10,studentName:'First Student',status:mode==='failure'?'Failed':'Completed',message:mode==='failure'?'Connection failed':'Verified',input:retryInput}];
     if(mode!=='failure'){state.rooms[0].occupants[0].notes=mode==='return'?'':mode==='retry'?'Retry snapshot':'Selected student note';state.rooms[0].occupants[0].intentionalSingle=mode!=='return';state.baselineRooms=structuredClone(state.rooms);}}
    return route.fulfill({json:{pending:!done,state:{...state,rooms:[],baselineRooms:[]}}});
   }
   throw new Error('Unexpected '+handler);
  });
  await page.goto('http://housing.test/');await page.addScriptTag({content:script});await page.waitForFunction(()=>document.querySelector('#housing-period').options.length===2);await page.selectOption('#housing-period','2');await page.waitForFunction(()=>document.querySelector('#housing-summary').textContent.startsWith('2 assigned'));
  if(mode==='busy')assert(await page.getByRole('button',{name:'Send First Student to Elements',exact:true}).isDisabled());
  else if(mode==='return')await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('sent and verified'));
  else{
   assert.equal(await page.locator('#housing-apply').isDisabled(),true);assert.equal(await page.getByRole('button',{name:'Send First Student to Elements',exact:true}).isDisabled(),false);
   await page.fill('input[aria-label="Notes for Other Student"]','Keep other unsaved edit');await page.locator('input[aria-label="Notes for Other Student"]').dispatchEvent('change');
   await page.fill('input[aria-label="Notes for First Student"]','Selected student note');await page.locator('input[aria-label="Notes for First Student"]').dispatchEvent('change');await page.check('input[aria-label="Intentional single for First Student"]');
   page.once('dialog',d=>{assert.match(d.message(),/Send only First Student/);assert.match(d.message(),/\$4,625.00/);confirmed=mode!=='cancel';return confirmed?d.accept():d.dismiss();});
   if(mode==='retry')await page.getByRole('button',{name:'Review and retry this student',exact:true}).click();
   else await page.getByRole('button',{name:'Send First Student to Elements',exact:true}).click();
   if(mode==='cancel')await page.waitForFunction(()=>document.querySelector('#housing-workspace').getAttribute('aria-busy')==='false');
   else if(mode==='status-failure')await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('status could not be checked'));
   else if(mode==='failure')await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('could not be completed'));
   else await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('sent and verified'));
   assert.equal(await page.locator('input[aria-label="Notes for Other Student"]').inputValue(),'Keep other unsaved edit');
   if(['success','retry'].includes(mode)){assert.equal(await page.locator('#housing-progress-bar').getAttribute('value'),'100');assert.match(await page.locator('#housing-summary').innerText(),/Unsaved changes/);}
   if(mode==='failure')assert.match(await page.locator('#housing-progress-failures').innerText(),/First Student.*Connection failed/);
  }
  assert.equal(calls.filter(x=>['Save','Refresh'].includes(x.handler)).length,0);assert.equal(calls.filter(x=>x.handler==='Apply').length,['busy','return','cancel'].includes(mode)?0:1);
  assert.equal(await page.locator('input[aria-label^="Select "]').count(),2);assert.deepEqual(errors,[]);assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
  if(mode==='success'&&process.env.HOUSING_QA_DIR)await page.screenshot({path:path.join(process.env.HOUSING_QA_DIR,`single-${width}.png`),fullPage:true});
  console.log(`PASS single ${mode} at ${width}px`);passed++;await page.close();
 }console.log(`${passed} single-send browser scenarios passed.`);}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exit(1)});
