const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require(process.env.CAMPUSFLOW_PLAYWRIGHT_PATH||'playwright');
const root=path.resolve(__dirname,'../..'),base=path.join(root,'src/CampusFlow.Web/Pages/Admin/Housing');
let markup=fs.readFileSync(path.join(base,'Assignments.cshtml'),'utf8').replace(/@if \(Model.CanApplyToElements\)\s*\{([\s\S]*?)\}\s*else\s*\{[\s\S]*?\}/g,'$1').replace(/@if \(Model.CanApplyToElements\)\s*\{([\s\S]*?)\}/g,'$1').replace('@Html.AntiForgeryToken()','<input name="__RequestVerificationToken" value="test" type="hidden">').replace('@Model.EnvironmentName','NON-PRODUCTION').split('\n').filter(x=>!x.trimStart().startsWith('@')).join('\n');
const script=fs.readFileSync(path.join(base,'Assignments.js'),'utf8'),css=fs.readFileSync(path.join(base,'Assignments.css'),'utf8');
const rooms=[{id:1,building:'Bridges Hall',name:'101',capacity:2,occupants:[{studentUid:10,name:'First Student',rate:'Standard',intentionalSingle:false,notes:''}]},{id:2,building:'Commuter',name:'1',capacity:10,occupants:[{studentUid:20,name:'Other Student',rate:'Standard',intentionalSingle:false,notes:''}]}];
(async()=>{
 const browser=await chromium.launch({headless:true,executablePath:'/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'});let passed=0;
 try{for(const mode of ['success','failure-retry','cancel','reload','undo'])for(const width of [390,1440]){
  const page=await browser.newPage({viewport:{width,height:1000}}),errors=[];let applies=0,previews=0,polls=0;
  let state={id:'draft',periodId:2,revision:'revision',refreshedAt:'2026-12-17T12:00:00Z',rooms:structuredClone(rooms),baselineRooms:structuredClone(rooms),studentSends:[]};
  if(mode==='reload')state.rooms[0].occupants=[];
  page.on('pageerror',e=>errors.push(e.message));await page.addInitScript(()=>{const original=setTimeout;window.setTimeout=(fn,ms,...args)=>original(fn,ms===3000?10:ms,...args);});
  await page.route('http://housing.test/**',async route=>{
   const req=route.request(),handler=new URL(req.url()).searchParams.get('handler');
   if(req.isNavigationRequest())return route.fulfill({contentType:'text/html',body:'<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><style>body{font:16px system-ui;margin:12px}'+css+'</style>'+markup});
   if(handler==='Periods')return route.fulfill({json:[{id:2,name:'Spring 2027'}]});
   if(handler==='Setup')return route.fulfill({json:{periodId:2,missingCommuterRooms:[]}});
   if(handler==='Draft')return route.fulfill({json:state});
   if(handler==='StudentPreview'){
    const input=req.postDataJSON();assert.equal(input.studentUid,10);assert.equal(input.roomId,null);assert.equal(input.removeAssignment,true);assert.equal(input.confirmed,false);previews++;
    return route.fulfill({json:{studentName:'First Student',room:'No housing assignment (remove housing)',charges:0,reviewVersion:'removal-only'}});
   }
   if(handler==='Apply'){
    const input=req.postDataJSON();assert.equal(input.studentUid,10);assert.equal(input.roomId,null);assert.equal(input.removeAssignment,true);assert.equal(input.confirmed,true);assert.equal(input.singleReviewVersion,'removal-only');applies++;polls=0;
    state={...state,recoveryJobMode:'single',recoveryJobId:'dispatch',recoveryJobStatus:'Queued'};
    return route.fulfill({json:{jobId:'job',dispatchId:'dispatch',mode:'single',state}});
   }
   if(handler==='RecoveryStatus'){
    const done=++polls>1,failed=mode==='failure-retry'&&applies===1;
    state={...state,singleSendStudentUid:10,progressTotal:2,progressCompleted:done&&!failed?2:0,progressPercent:done&&!failed?100:0,
     recoveryJobStatus:done?(failed?'Failed':'Completed'):'Running',recoveryJobMessage:failed?'Removal could not be completed. Other pending changes are retained.':'Removal verified',recoveryAvailable:false};
    if(done){state.studentSends=[{studentUid:10,studentName:'First Student',status:failed?'Failed':'Completed',message:failed?'Connection interrupted':'Verified',input:{studentUid:10,roomId:null,removeAssignment:true}}];if(!failed){state.rooms[0].occupants=[];state.baselineRooms[0].occupants=[];}}
    return route.fulfill({json:{pending:!done,state:{...state,rooms:[],baselineRooms:[]}}});
   }
   throw new Error('Unexpected housing request '+handler);
  });
  await page.goto('http://housing.test/');await page.addScriptTag({content:script});await page.waitForFunction(()=>document.querySelector('#housing-period').options.length===2);await page.selectOption('#housing-period','2');await page.waitForFunction(()=>document.querySelector('#housing-rows').children.length>0);
  await page.fill('input[aria-label="Notes for Other Student"]','Other unsaved edit');await page.locator('input[aria-label="Notes for Other Student"]').dispatchEvent('change');
  if(mode!=='reload'){page.once('dialog',d=>d.accept());await page.getByRole('button',{name:'Remove First Student from Bridges Hall 101',exact:true}).click();}
  assert(await page.locator('#housing-removals').isVisible());assert.equal(await page.locator('#housing-removal-list li').count(),1);
  if(process.env.CF_V20_UI_DIR&&mode==='reload'){fs.mkdirSync(process.env.CF_V20_UI_DIR,{recursive:true});await page.screenshot({path:path.join(process.env.CF_V20_UI_DIR,'pending-removals-'+width+'.png'),fullPage:true});}
  if(mode==='undo'){
   await page.getByRole('button',{name:'Undo removal for First Student',exact:true}).click();assert.equal(await page.locator('#housing-removals').isVisible(),false);assert.equal(await page.locator('input[aria-label="Notes for First Student"]').count(),1);assert.equal(applies,0);
  }else{
   page.once('dialog',d=>{assert.match(d.message(),/Remove only First Student/);assert.match(d.message(),/unposted housing charges/);return mode==='cancel'?d.dismiss():d.accept();});
   const sendRemoval=page.getByRole('button',{name:'Send removal for First Student to Elements',exact:true});
   if(mode==='reload'){await sendRemoval.focus();await sendRemoval.press('Enter');}else await sendRemoval.click();
   if(mode==='cancel'){await page.waitForFunction(()=>document.querySelector('#housing-workspace').getAttribute('aria-busy')==='false');assert.equal(applies,0);assert(await page.locator('#housing-removals').isVisible());}
   else{
    if(mode==='failure-retry'){
     await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('could not be completed'));assert(await page.locator('#housing-removals').isVisible());
     page.once('dialog',d=>d.accept());await page.getByRole('button',{name:'Review and retry this student',exact:true}).click();
    }
    try {await page.waitForFunction(()=>document.querySelector('#housing-message').textContent.includes('sent and verified'));}
    catch(error){throw new Error(JSON.stringify({mode,width,applies,previews,polls,message:await page.locator('#housing-message').textContent(),errors}),{cause:error});}
    assert.equal(await page.locator('#housing-removals').isVisible(),false);assert.equal(applies,mode==='failure-retry'?2:1);
    assert.equal(await page.locator('input[aria-label="Notes for First Student"]').count(),0);
   }
   assert.equal(previews,mode==='failure-retry'?2:1);
  }
  assert.equal(await page.locator('input[aria-label="Notes for Other Student"]').inputValue(),'Other unsaved edit');assert.deepEqual(errors,[]);
  if(process.env.CF_V20_UI_DIR&&mode==='reload'){fs.mkdirSync(process.env.CF_V20_UI_DIR,{recursive:true});await page.screenshot({path:path.join(process.env.CF_V20_UI_DIR,'housing-removal-'+width+'.png'),fullPage:true});}
  console.log('PASS removal '+mode+' '+width);await page.close();passed++;
 }}finally{await browser.close();}
 console.log(JSON.stringify({scenarioCount:passed,realScript:true,liveElementsCalled:false}));
})().catch(e=>{console.error(e);process.exitCode=1;});
