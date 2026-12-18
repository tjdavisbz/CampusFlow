(() => {
    'use strict';
    const root = document.getElementById('housing-workspace');
    const el = name => document.getElementById('housing-' + name);
    let state = null, dirty = false, busy = false, selectedRoom = null, loadedPeriod = '';
    let recovery = null;
    const money = value => new Intl.NumberFormat('en-US', { style:'currency', currency:'USD' }).format(value);
    const blocked = () => ['Queued','Running','Needs review'].includes(state?.applyStatus);
    const editingBlocked = () => ['Queued','Running'].includes(state?.applyStatus);
    const selected = new Set();
    const removedOccupants = new Map();
    const rates = ['Unreviewed','Standard','AIC Triple Room','Savell Triple Occupancy'];
    function message(text, error = false) { el('message').textContent = text; el('message').dataset.error = error; }
    function overCapacityRooms() { return state ? state.rooms.filter(room => room.occupants.length > room.capacity) : []; }
    function capacityWarning() {
        const rooms = overCapacityRooms(), warning = el('capacity-warning'), list = el('capacity-list');
        warning.hidden = !rooms.length;
        list.replaceChildren();
        if (!rooms.length) return;
        el('capacity-title').textContent = `${rooms.length} room${rooms.length === 1 ? '' : 's'} over capacity — review affected rooms`;
        rooms.forEach(room => {
            const item = document.createElement('li');
            item.textContent = `${room.building} / ${room.name}: ${room.occupants.length} assigned, capacity ${room.capacity}`;
            list.append(item);
        });
    }
    function controls() {
        el('period').disabled = busy;
        el('refresh').disabled = busy || !el('period').value || blocked();
        ['save','preview'].forEach(x => el(x).disabled = busy || !state || blocked());
        if (el('apply')) el('apply').disabled = busy || !state || blocked();
        el('clear').disabled = busy || !state || !selected.size || editingBlocked();
        el('rows').querySelectorAll('input,select,button').forEach(x => x.disabled = busy || editingBlocked());
        el('removal-list')?.querySelectorAll('button').forEach(x => x.disabled = busy || editingBlocked());
        if (el('recovery')) {
            el('recovery').hidden = !(state?.recoveryAvailable ?? state?.applyStatus === 'Needs review');
            el('recovery-failure').textContent = state?.applyFailure || 'The last operation could not be confirmed. Review live Elements data.';
            el('review-recovery').disabled = busy;
            el('resume').disabled = busy || !recovery || !el('recovery-confirmed').checked || !el('recovery-reason').value.trim();
        }
        updateSelectionUi();
        renderProgress();
    }
    async function request(handler, body, parameters = {}) {
        const url = new URL(location.href); url.search = new URLSearchParams({ handler, ...parameters });
        const response = await fetch(url, { method: body === undefined ? 'GET' : 'POST',
            headers: { 'Content-Type': 'application/json', RequestVerificationToken: root.querySelector('[name="__RequestVerificationToken"]').value },
            body: body === undefined ? undefined : JSON.stringify(body) });
        const text = await response.text(); let data;
        try { data = text ? JSON.parse(text) : null; } catch { throw new Error('The request could not be completed. Check the application log, then retry. Your unsaved draft is still here.'); }
        if (!response.ok) throw new Error(data?.error?.message || data?.message || 'The request failed. Your unsaved draft is still here.');
        return data;
    }
    async function run(action) { if (busy) return; busy = true; root.setAttribute('aria-busy','true'); controls(); try { await action(); } catch (e) { message(e.message, true); } finally { busy = false; root.setAttribute('aria-busy','false'); controls(); } }
    function changed() { dirty = true; el('changes').hidden = true; summary(); }
    function summary() {
        capacityWarning();
        if (!state) { el('summary').textContent = 'No saved draft. Refresh to load rooms and assignments from Elements.'; return; }
        const assigned = state.rooms.reduce((n,r) => n + r.occupants.length, 0);
        const beds = state.rooms.reduce((n,r) => n + r.capacity, 0);
        el('summary').textContent = `${assigned} assigned · ${beds - assigned} vacant · ${state.rooms.length} rooms · ${dirty ? 'Unsaved changes' : 'Draft saved'}${state.applyStatus ? ' · Last apply: '+state.applyStatus : ''} · Last refresh ${new Date(state.refreshedAt).toLocaleString()}`;
    }
    function cell(row, text) { const td = document.createElement('td'); if (text !== undefined) td.textContent = text; row.append(td); return td; }
    function input(type, label, value, change) {
        const i = document.createElement('input'); i.type = type; i.setAttribute('aria-label', label);
        if (type === 'checkbox') i.checked = value; else { i.value = value; i.className = 'form-control'; }
        i.addEventListener('change', () => change(type === 'checkbox' ? i.checked : i.value)); return i;
    }
    function matchesFilter(room, occupant, filter) {
        if (el('dorm').value && room.building !== el('dorm').value) return false;
        if (!filter) return true;
        return [room.building, room.name, occupant?.name, occupant?.rate, occupant?.notes,
            occupant ? (occupant.intentionalSingle ? 'intentional single yes' : 'intentional single no') : 'vacant']
            .join(' ').toLowerCase().includes(filter);
    }
    function filteredStudentIds() {
        if (!state) return [];
        const filter = el('filter').value.trim().toLowerCase();
        return state.rooms.flatMap(room => room.occupants
            .filter(occupant => matchesFilter(room, occupant, filter))
            .map(occupant => occupant.studentUid));
    }
    function selectedOccupants() {
        if (!state) return [];
        return state.rooms.flatMap(room => room.occupants).filter(occupant => selected.has(occupant.studentUid));
    }
    function updateSelectionUi() {
        const existing = new Set(state ? state.rooms.flatMap(room => room.occupants.map(o => o.studentUid)) : []);
        [...selected].forEach(id => { if (!existing.has(id)) selected.delete(id); });
        const filtered = filteredStudentIds(), selectedFiltered = filtered.filter(id => selected.has(id));
        el('select-all').checked = filtered.length > 0 && selectedFiltered.length === filtered.length;
        el('select-all').indeterminate = selectedFiltered.length > 0 && selectedFiltered.length < filtered.length;
        el('select-all').disabled = busy || blocked() || !filtered.length;
        el('selected-count').textContent = selected.size ? `${selected.size} student${selected.size === 1 ? '' : 's'} selected.` : 'No students selected.';
        el('bulk-rate-enabled').disabled = busy || blocked() || !selected.size;
        el('bulk-notes-enabled').disabled = busy || blocked() || !selected.size;
        el('bulk-single-enabled').disabled = busy || blocked() || !selected.size;
        el('bulk-rate').disabled = busy || !selected.size || !el('bulk-rate-enabled').checked;
        el('bulk-notes').disabled = busy || !selected.size || !el('bulk-notes-enabled').checked;
        el('bulk-single').disabled = busy || !selected.size || !el('bulk-single-enabled').checked;
        el('bulk-apply').disabled = busy || blocked() || !selected.size ||
            (!el('bulk-rate-enabled').checked && !el('bulk-notes-enabled').checked && !el('bulk-single-enabled').checked);
    }
    function renderRemovals() {
        const section=el('removals'), list=el('removal-list');
        if(!section||!list)return;
        list.replaceChildren();
        const assigned=new Set((state?.rooms||[]).flatMap(room=>room.occupants.map(person=>person.studentUid)));
        const removed=(state?.baselineRooms||[]).flatMap(room=>room.occupants
            .filter(person=>!assigned.has(person.studentUid)).map(person=>({room,person})));
        section.hidden=!removed.length;
        removed.forEach(({room,person})=>{
            const item=document.createElement('li');
            const text=document.createElement('span');text.textContent=`${person.name} — ${room.building} / ${room.name}`;item.append(text);
            if(el('apply')) {
                const send=document.createElement('button');send.type='button';send.className='btn btn-sm btn-outline-primary';
                send.textContent='Send removal to Elements';send.setAttribute('aria-label','Send removal for '+person.name+' to Elements');
                send.onclick=()=>run(()=>sendStudent({studentUid:person.studentUid,roomId:null,removeAssignment:true}));item.append(send);
            }
            const undo=document.createElement('button');undo.type='button';undo.className='btn btn-sm btn-outline-secondary';undo.textContent='Undo removal';
            undo.setAttribute('aria-label','Undo removal for '+person.name);
            undo.onclick=()=>{
                const target=state.rooms.find(x=>x.id===room.id);
                if(!target||target.occupants.length>=target.capacity){message('The original room has no available bed. Assign this student to an available room instead.',true);return;}
                target.occupants.push({...person});removedOccupants.delete(person.studentUid);changed();render();
            };item.append(undo);list.append(item);
        });
    }
    function render() {
        const rows = el('rows'); rows.replaceChildren(); summary();renderRemovals();
        const dorm = el('dorm'), previous = dorm.value;
        const buildings = [...new Set((state?.rooms || []).map(room => room.building))].sort((a,b) => a.localeCompare(b));
        dorm.replaceChildren(new Option('All Dorms',''));
        buildings.forEach(building => dorm.add(new Option(building,building)));
        dorm.value = buildings.includes(previous) ? previous : '';
        if (!state) return;
        const filter = el('filter').value.toLowerCase();
        state.rooms.forEach(room => {
            const slots = Math.max(room.capacity, room.occupants.length, 1);
            for (let slot = 0; slot < slots; slot++) {
                const occupant = room.occupants[slot];
                if (!matchesFilter(room, occupant, filter)) continue;
                const row = document.createElement('tr'); rows.append(row);
                if (room.occupants.length > room.capacity) row.classList.add('housing-over-capacity');
                const select = cell(row);
                if (occupant) select.append(input('checkbox', 'Select ' + occupant.name, selected.has(occupant.studentUid), checked => { checked ? selected.add(occupant.studentUid) : selected.delete(occupant.studentUid); updateSelectionUi(); }));
                const roomCell = cell(row, `${room.building} / ${room.name}`);
                if (slot === 0 && room.occupants.length > room.capacity) {
                    const label = document.createElement('span'); label.className = 'housing-capacity-label';
                    label.textContent = `${room.occupants.length} assigned / ${room.capacity} allowed`;
                    roomCell.append(label);
                }
                const capacity = cell(row);
                if (slot === 0) {
                    const count = input('number', `Capacity for ${room.building} ${room.name}`, room.capacity, value => {
                        const n = Number(value);
                        if (!Number.isInteger(n) || n < room.occupants.length || n < 1 || n > 10) { message('Elements capacity must be between 1 and 10 and accommodate the students remaining in the room. Use multiple commuter rooms for larger groups.', true); render(); return; }
                        room.capacity = n; changed(); render();
                    }); count.min = Math.max(1, room.occupants.length); count.max = 10; capacity.append(count);
                }
                const student = cell(row);
                if (occupant) student.textContent = occupant.name;
                else if (slot < room.capacity) {
                    const button = document.createElement('button'); button.type = 'button'; button.className = 'btn btn-sm btn-outline-primary'; button.textContent = 'Assign student';
                    button.onclick = () => { selectedRoom = room; el('search-results').replaceChildren(); el('students').showModal(); el('search').focus(); }; student.append(button);
                } else student.textContent = 'No available beds';
                const assignment = cell(row), single = cell(row), rate = cell(row), notes = cell(row);
                if (!occupant) continue;
                const remove = document.createElement('button'); remove.type = 'button'; remove.className = 'btn btn-sm btn-outline-danger'; remove.textContent = 'Remove';
                remove.setAttribute('aria-label', 'Remove ' + occupant.name + ' from ' + room.building + ' ' + room.name);
                remove.onclick = () => {
                    if (!confirm(`Remove ${occupant.name} from ${room.building} / ${room.name} in this draft? Elements will not change until you apply the draft.`)) return;
                    removedOccupants.set(occupant.studentUid, { ...occupant });
                    room.occupants = room.occupants.filter(o => o.studentUid !== occupant.studentUid);
                    selected.delete(occupant.studentUid); changed(); render();
                };
                assignment.append(remove);
                if (el('apply')) {
                    const send = document.createElement('button'); send.type = 'button';
                    send.className = 'btn btn-sm btn-outline-primary housing-row-send'; send.textContent = 'Send to Elements';
                    send.setAttribute('aria-label', 'Send ' + occupant.name + ' to Elements');
                    send.onclick = () => run(() => sendStudent({studentUid:occupant.studentUid,roomId:room.id,
                        rate:occupant.rate,intentionalSingle:occupant.intentionalSingle,notes:occupant.notes}));
                    assignment.append(send);
                    const result = state.studentSends?.find(x => x.studentUid === occupant.studentUid);
                    if (result) { const label=document.createElement('span');label.className='housing-send-result';
                        label.textContent=result.status === 'Completed' ? 'Last send verified' : 'Last send needs attention';assignment.append(label); }
                }
                single.append(input('checkbox', 'Intentional single for ' + occupant.name, occupant.intentionalSingle, v => { occupant.intentionalSingle = v; changed(); }));
                const choice = document.createElement('select'); choice.className = 'form-select'; choice.setAttribute('aria-label', 'Rate for ' + occupant.name);
                rates.forEach(x => choice.add(new Option(x,x)));
                choice.value = occupant.rate; choice.onchange = () => { occupant.rate = choice.value; changed(); }; rate.append(choice);
                const note = input('text', 'Notes for ' + occupant.name, occupant.notes, v => { occupant.notes = v; changed(); }); note.maxLength = 2000; notes.append(note);
            }
        });
        controls();
    }
    el('dorm').onchange = () => { selected.clear(); render(); };
    async function showSetup(periodId) {
        el('setup').hidden = !periodId;
        el('setup-missing').hidden = true;
        el('setup-rooms').replaceChildren();
        if (!periodId) return;
        el('setup-counts').textContent = 'Checking commuter rooms…';
        try {
            const setup = await request('Setup', undefined, {periodId});
            el('setup-counts').textContent = `${setup.periodName}: ${setup.periodCommuterRoomCount} commuter rooms in this period; ${setup.masterCommuterRoomCount} active commuter rooms under Properties in Elements.`;
            const missing = setup.missingCommuterRooms || [];
            el('setup-missing').hidden = !missing.length;
            missing.forEach(name => { const item = document.createElement('li'); item.textContent = name; el('setup-rooms').append(item); });
        } catch {
            el('setup-counts').textContent = 'Commuter room setup could not be checked. Reload the period to try again. No assignments were changed.';
        }
    }
    el('period').onchange = () => run(async () => {
        if (dirty && !confirm('Discard unsaved edits and open the selected period?')) { el('period').value = loadedPeriod; return; }
        const next = el('period').value;
        resetRecovery();
        try {
            const draft = next ? await request('Draft', undefined, {periodId:next}) : null;
            removedOccupants.clear(); state = draft; loadedPeriod = next; dirty = false; selected.clear(); render(); message(state?.applyFailure || '', !!state?.applyFailure); await showSetup(next);
            if (['Queued','Running'].includes(state?.recoveryJobStatus) && !state.recoveryAvailable)
                await watchRecovery({dispatchId:state.recoveryJobId,periodId:state.periodId,mode:state.recoveryJobMode});
        }
        catch (e) { el('period').value = loadedPeriod; throw e; }
    });
    el('refresh').onclick = () => run(async () => {
        if (!confirm('Refresh from Elements will replace this CampusFlow draft. Any changes not applied—including saved draft assignments, rate choices, notes, and unsaved edits—will be lost. Rate choices and intentional-single flags from the last successful Apply will be kept. This action will not change Elements. Continue?')) return;
        removedOccupants.clear(); state = await request('Refresh', { periodId:Number(el('period').value), revision:state?.revision, confirmed:true }); dirty = false; selected.clear(); render(); message('Refreshed from Elements. No Elements data was changed.'); await showSetup(el('period').value);
    });
    async function save() { state = await request('Save', state); dirty = false; render(); message('Draft saved in CampusFlow. Elements is unchanged.'); }
    function resetRecovery() {
        recovery = null;
        if (!el('recovery')) return;
        el('recovery-preview').hidden = true;
        el('recovery-confirmed').checked = false;
        el('recovery-reason').value = '';
    }
    async function reloadAfterFailure() {
        try {
            const saved=await request('Draft',undefined,{periodId:state.periodId});
            if(saved?.id===state.id) {
                const localRooms=state.rooms;
                state={...saved,rooms:localRooms};
                dirty=JSON.stringify(localRooms)!==JSON.stringify(saved.rooms);
            }
        } catch { /* Keep the last known status and all local edits until it can be checked. */ }
        resetRecovery();render();
    }
    function renderProgress() {
        if (!el('progress')) return;
        const total=state?.progressTotal||0, done=state?.progressCompleted||0;
        const failedSends=(state?.studentSends||[]).filter(x=>x.status!=='Completed');
        const failures=state?.failedWork||[];
        el('progress').hidden=!state || (!total&&!state.applyStatus&&!state.recoveryJobStatus&&!failedSends.length);
        const bar=el('progress-bar');
        if(total) bar.value=Math.min(100,Math.floor(done*100/total));
        else if(state?.recoveryJobStatus==='Completed'||state?.applyStatus==='Completed')bar.value=100;
        else bar.removeAttribute('value');
        el('progress-title').textContent=state?.recoveryJobMode==='single'?'Individual assignment send':'Housing work progress';
        el('progress-counts').textContent=total
            ? `${Math.min(100,Math.floor(done*100/total))}% · ${done} of ${total} steps verified · ${failures.length} failed · ${Math.max(0,total-done-failures.length)} remaining`
            : `${state?.verifiedRoomOperations||0} room operations verified · ${state?.recoveryJobStatus||state?.applyStatus||'Ready'}`;
        el('progress-stage').textContent=state?.currentStep||state?.recoveryJobMessage||'Waiting for housing work to start.';
        const list=el('progress-failures');list.replaceChildren();
        failures.filter(f=>!failedSends.some(x=>x.studentUid===f.studentUid)).forEach(f=>{
            const item=document.createElement('li');item.textContent=[f.studentName,f.stage,f.message].filter(Boolean).join(' — ');list.append(item);
        });
        failedSends.forEach(result=>{
            const item=document.createElement('li');item.textContent=`${result.studentName||'Student '+result.studentUid}: ${result.message}`;
            const retry=document.createElement('button');retry.type='button';retry.className='btn btn-sm btn-outline-primary';retry.textContent='Review and retry this student';
            retry.disabled=busy||editingBlocked();retry.onclick=()=>run(()=>sendStudent(result.input));item.append(retry);list.append(item);
        });
        el('retry-remaining').hidden=!state?.recoveryAvailable;el('retry-remaining').disabled=busy;
    }
    async function sendStudent(target) {
        const input={periodId:state.periodId,revision:state.revision,studentUid:target.studentUid,roomId:target.roomId,
            rate:target.rate,intentionalSingle:!!target.intentionalSingle,notes:target.notes||'',removeAssignment:!!target.removeAssignment,confirmed:false};
        const preview=await request('StudentPreview',input);
        const confirmation=input.removeAssignment
            ? `Remove only ${preview.studentName} from housing in ${root.dataset.environment} Elements?\n\nThis also removes this student's unposted housing charges from the CampusFlow housing batch. Other students and pending draft changes are retained.`
            : `Send only ${preview.studentName} to ${preview.room} in ${root.dataset.environment} Elements?\n\nCalculated housing charges: ${money(preview.charges)}.\n\nOnly this student's assignment and housing charges will be sent. Other saved or unsaved changes will stay here.`;
        if(!confirm(confirmation))return;
        const localRooms=state.rooms;
        const ticket=await request('Apply',{...input,confirmed:true,singleReviewVersion:preview.reviewVersion});
        state={...ticket.state,rooms:localRooms};render();
        await watchRecovery(ticket,true);
    }
    async function finishPolling(keepLocalRows,ticket) {
        const localRooms=state.rooms;
        const saved=await request('Draft',undefined,{periodId:state.periodId});
        if(keepLocalRows) {
            if(saved.studentSends?.some(x=>x.studentUid===state.singleSendStudentUid&&x.status==='Completed')) {
                const id=state.singleSendStudentUid;
                const room=saved.rooms.find(r=>r.occupants.some(o=>o.studentUid===id));
                localRooms.forEach(r=>r.occupants=r.occupants.filter(o=>o.studentUid!==id));
                if(room)localRooms.find(r=>r.id===room.id)?.occupants.push(room.occupants.find(o=>o.studentUid===id));
                removedOccupants.delete(id);
            }
            state={...saved,rooms:localRooms};dirty=JSON.stringify(localRooms)!==JSON.stringify(saved.rooms);
        } else {state=saved;dirty=false;}
        render();
    }
    async function watchRecovery(ticket,keepLocalRows=false) {
        const periodId = ticket.periodId ?? state.periodId;
        message('Housing work is running in the background. You may leave and return to check progress.');
        for (let poll = 0; poll < 600; poll++) {
            await new Promise(resolve => setTimeout(resolve, 3000));
            let status;
            try { status = await request('RecoveryStatus', undefined, {periodId, ...(ticket.jobId ? {jobId:ticket.jobId} : {})}); }
            catch {
                await reloadAfterFailure();
                throw new Error('Housing work status could not be checked. Work may still be running in the background. Your saved plan is retained; reload this period to check before trying again.');
            }
            if (!status.state || status.state.id !== state.id) throw new Error('The saved recovery plan changed. Reload this period before continuing.');
            const rows=state.rooms,baseline=state.baselineRooms;
            state={...state,...status.state,rooms:rows,baselineRooms:baseline};render();
            if (state.recoveryJobId === ticket.dispatchId) {
                if (state.recoveryJobStatus === 'Completed' && (state.applyStatus === 'Completed'||state.recoveryJobMode==='single'||ticket.mode==='single')) {
                    await finishPolling(keepLocalRows,ticket);
                    if(!keepLocalRows)removedOccupants.clear();
                    message(ticket.mode==='single'||state.recoveryJobMode==='single'
                        ? 'This student’s room assignment and housing charges were sent and verified. Other pending changes were preserved.'
                        : 'The reviewed housing work was applied and verified. The saved plan and prior run history were preserved. No separate Apply is needed.');
                    return;
                }
                if (state.recoveryJobStatus === 'Failed') {
                    await finishPolling(keepLocalRows,ticket);resetRecovery();render();
                    throw new Error(state.recoveryJobMessage || 'Recovery stopped. The saved plan is retained. Review recovery before another attempt.');
                }
                if (state.recoveryAvailable) {
                    resetRecovery();render();
                    throw new Error('Recovery stopped reporting progress. Review the live assignments before resuming the retained saved plan.');
                }
                message(`Housing work is running in the background · ${state.progressCompleted||state.verifiedRoomOperations||0} steps verified. You may leave and return to check progress.`);
            } else if (ticket.jobId && !status.pending) {
                resetRecovery();render();
                throw new Error('Recovery could not start because the saved run or your access changed. The plan is retained. Review recovery again.');
            } else message('Housing work is queued. The saved plan is retained. You may leave and return.');
        }
        throw new Error('Housing work is taking longer than expected. It may still be running. Reload this period to check its status.');
    }
    if(el('retry-remaining'))el('retry-remaining').onclick=async()=>{
        await el('review-recovery').onclick();
        if(recovery) {el('recovery-reason').value='Reviewed remaining housing work for retry';controls();el('recovery-preview').scrollIntoView({block:'nearest'});}
    };
    if (el('review-recovery')) {
        el('recovery-confirmed').onchange = controls;
        el('recovery-reason').oninput = controls;
        el('review-recovery').onclick = () => run(async () => {
            resetRecovery();
            const preview = await request('Recovery', undefined, {periodId:state.periodId});
            if (preview.revision !== state.revision) { await reloadAfterFailure(); throw new Error('The saved run changed. Review recovery again.'); }
            recovery = preview;
            const billingOnly = preview.mode === 'billing', partial = preview.mode === 'partial';
            el('resume').textContent = partial ? 'Resume remaining housing changes' : billingOnly ? 'Resume pending housing charges' : 'Resume remaining commuter assignments';
            el('recovery-counts').textContent = partial
                ? `${preview.savedAssignments} saved assignments retained · ${preview.remainingRemovals} remaining removals · ${preview.remainingAssignments} remaining assignments · ${(preview.billingChanges || []).length} students with reviewed charges.`
                : billingOnly
                ? `${preview.savedAssignments} saved assignments retained · all room changes complete · ${(preview.billingChanges || []).length} students with pending charge reconciliation.`
                : `${preview.savedAssignments} saved assignments retained · ${preview.alreadyAssigned} added commuter assignments already complete · ${preview.remainingAssignments} remaining · ${preview.historicalAssignmentsToClear || 0} deleted historical room records to deallocate first.`;
            el('recovery-explanation').textContent = partial
                ? 'Only the remaining room changes and reviewed charges below will be completed. Completed operations and the saved plan are preserved. Posted charges and unrelated billing are protected. No separate Apply is needed.'
                : billingOnly
                ? 'Only the reviewed housing charges below will be reconciled. Completed room assignments will be checked and preserved. Posted charges and unrelated billing are protected. Recovery runs in the background; no separate Apply is needed.'
                : 'Only remaining commuter assignments will be completed. All existing billing charges are preserved. Recovery runs in the background; no separate Apply is needed.';
            const billingList = el('recovery-billing-lines');
            billingList.replaceChildren(); billingList.hidden = !(billingOnly || partial);
            const roomList = el('recovery-room-lines'); roomList.replaceChildren(); roomList.hidden = !partial;
            (preview.roomChanges || []).forEach(line => { const li=document.createElement('li'); li.textContent=`${line.studentName || line.studentUid}: ${line.currentRoom} → ${line.proposedRoom}`; roomList.append(li); });
            (preview.billingChanges || []).forEach(line => {
                const li = document.createElement('li');
                li.textContent = line.currentAmountVerified === false
                    ? `${line.studentName || line.studentUid}: replace existing housing charges with ${money(line.proposedAmount)}`
                    : `${line.studentName || line.studentUid}: ${money(line.currentAmount)} currently in housing charges → ${money(line.proposedAmount)} after reconciliation`;
                billingList.append(li);
            });
            el('recovery-preview').hidden = false;
            message('Recovery reviewed. No Elements data was changed.');
        });
        el('resume').onclick = () => run(async () => {
            if (!recovery || !el('recovery-confirmed').checked || !el('recovery-reason').value.trim()) return;
            const billingOnly = recovery.mode === 'billing', partial = recovery.mode === 'partial';
            const confirmation = partial
                ? `Resume ${recovery.remainingRemovals} remaining removals, ${recovery.remainingAssignments} remaining assignments and the reviewed housing charges in ${root.dataset.environment} Elements? Only unfinished room operations will be performed. Review every charge shown; the saved plan and history will be retained.`
                : billingOnly
                ? `Reconcile the reviewed housing charges for ${(recovery.billingChanges || []).length} students in ${root.dataset.environment} Elements? This may replace or remove their unposted housing charges as shown in the preview. Completed room assignments will not be repeated. The saved plan and prior history will be retained.`
                : `Resume ${recovery.remainingAssignments} remaining commuter assignments in ${root.dataset.environment} Elements? ${recovery.historicalAssignmentsToClear || 0} reviewed deleted historical room records will be explicitly deallocated first. Already completed assignments will be checked and skipped. No billing charges will be changed. The saved plan and prior run history will be retained.`;
            if (!confirm(confirmation)) return;
            let ticket;
            message('Starting reviewed housing recovery in the background. No separate Apply is needed.');
            try { ticket = await request('Resume', {...recovery, reason:el('recovery-reason').value.trim(), confirmed:true}); }
            catch (error) { await reloadAfterFailure(); throw error; }
            state = ticket.state; resetRecovery(); dirty = false; selected.clear(); render();
            await watchRecovery(ticket);
        });
    }
    el('save').onclick = () => run(save);
    el('preview').onclick = () => run(async () => {
        if (dirty) await save();
        const changes = await request('Preview', undefined, {periodId:state.periodId});
        const list = el('changes').querySelector('ul'); list.replaceChildren();
        (changes.length ? changes : [{action:'No assignment changes',detail:'The saved assignments and capacities match the last refresh.'}]).forEach(c => { const li = document.createElement('li'); li.textContent = `${c.action}: ${c.detail}`; list.append(li); });
        el('changes').hidden = false; el('changes').scrollIntoView({behavior:'smooth'});
    });
    if (el('apply')) el('apply').onclick = () => run(async () => {
        if (dirty) await save();
        const rateRevision = await request('RateRevision', undefined, {periodId:state.periodId});
        const changes = await request('Preview', undefined, {periodId:state.periodId});
        if (rateRevision !== await request('RateRevision', undefined, {periodId:state.periodId}))
            throw new Error('Housing fee amounts changed during the preview. Review again before applying.');
        const actionable = changes.filter(x => ['Assign','Move','Remove','Rate review','Capacity'].includes(x.action));
        if (!actionable.length) { message('There are no assignment, rate or capacity changes to apply to Elements.'); return; }
        const listed = changes.slice(0, 16).map(x => `${x.action}: ${x.detail}`).join('\n');
        const more = changes.length > 16 ? `\n…and ${changes.length - 16} more changes.` : '';
        if (!confirm(`Apply ${actionable.length} assignment/rate/capacity change(s) to ${root.dataset.environment} Elements?\n\n${listed}${more}\n\nFor each affected student, CampusFlow will replace matching unposted housing batch charges with its proposed charges. Posted ledger transactions and other students' entries will not be changed. Continue?`)) return;
        let ticket;
        try {
            ticket = await request('Apply', {periodId:state.periodId, revision:state.revision,
                rateRevision, confirmed:true});
        } catch (error) {
            // Read the saved draft, never Refresh from Elements: a failed/uncertain apply
            // must not discard the assignments staff already entered.
            await reloadAfterFailure();
            throw error;
        }
        state = ticket.state; dirty = false; selected.clear(); render();
        await watchRecovery(ticket);
    });
    el('clear').onclick = () => {
        if (!selected.size || !confirm(`Clear ${selected.size} selected assignments from the draft? Students remain assigned in Elements until you apply the draft.`)) return;
        state.rooms.forEach(r => { r.occupants.filter(o => selected.has(o.studentUid)).forEach(o => removedOccupants.set(o.studentUid, { ...o })); r.occupants = r.occupants.filter(o => !selected.has(o.studentUid)); }); selected.clear(); changed(); render();
    };
    el('filter').oninput = render;
    el('select-all').onchange = () => {
        const ids = filteredStudentIds();
        ids.forEach(id => el('select-all').checked ? selected.add(id) : selected.delete(id));
        render();
    };
    ['bulk-rate-enabled','bulk-notes-enabled','bulk-single-enabled'].forEach(name => el(name).onchange = updateSelectionUi);
    el('bulk-apply').onclick = () => {
        const occupants = selectedOccupants();
        if (!occupants.length) return;
        const updateRate = el('bulk-rate-enabled').checked, updateNotes = el('bulk-notes-enabled').checked,
            updateSingle = el('bulk-single-enabled').checked;
        if (!updateRate && !updateNotes && !updateSingle) return;
        if (!confirm(`Apply the selected changes to ${occupants.length} student${occupants.length === 1 ? '' : 's'} in this draft?`)) return;
        occupants.forEach(occupant => {
            if (updateRate) occupant.rate = el('bulk-rate').value;
            if (updateNotes) occupant.notes = el('bulk-notes').value;
            if (updateSingle) occupant.intentionalSingle = el('bulk-single').value === 'true';
        });
        changed(); render(); message(`Updated ${occupants.length} selected student${occupants.length === 1 ? '' : 's'}. Save the draft when ready.`);
    };
    el('close-search').onclick = () => el('students').close();
    el('search-form').onsubmit = event => { event.preventDefault(); run(async () => {
        const students = await request('Students', undefined, {query:el('search').value, periodId:state.periodId}); const results = el('search-results'); results.replaceChildren();
        if (!students.length) results.textContent = 'No matching students.';
        students.forEach(s => { const button = document.createElement('button'); button.type = 'button'; button.className = 'btn btn-outline-primary housing-student-result';
            button.textContent = `${s.name} · ${s.studentId}\nMiddle name: ${s.middleName || '—'} · Applicant status: ${s.applicantStatus || '—'} · Campus: ${s.campus || '—'}\nElements assignment this period: ${s.currentRoom}`;
            button.onclick = () => {
                const uid = Number(s.studentUid);
                const previousRoom = state.rooms.find(r => r.occupants.some(o => o.studentUid === uid));
                const baselineRoom = state.baselineRooms?.find(r => r.occupants.some(o => o.studentUid === uid));
                if (previousRoom === selectedRoom) { results.textContent = 'This student is already assigned to this room.'; return; }
                if (!previousRoom && !baselineRoom && s.currentRoom !== 'Not assigned') {
                    results.textContent = 'This student has an Elements assignment missing from the draft. Refresh from Elements before moving them.';
                    return;
                }
                if (selectedRoom.occupants.length >= selectedRoom.capacity) { results.textContent = 'This room is full. Increase capacity first.'; return; }
                if (previousRoom && !confirm(`Move ${s.name} from ${previousRoom.building} / ${previousRoom.name} to ${selectedRoom.building} / ${selectedRoom.name} in this draft? Elements will not change until you apply the draft.`)) return;
                const original = previousRoom?.occupants.find(o => o.studentUid === uid) ?? removedOccupants.get(uid) ??
                    baselineRoom?.occupants.find(o => o.studentUid === uid);
                const existing = original ? { ...original, rate: original.rate === 'Unreviewed' ? 'Standard' : original.rate } : null;
                if (previousRoom) previousRoom.occupants = previousRoom.occupants.filter(o => o.studentUid !== uid);
                selectedRoom.occupants.push(existing ?? {studentUid:uid,name:s.name,intentionalSingle:false,rate:'Standard',notes:''});
                changed(); el('students').close(); render();
            }; results.append(button); });
    }); };
    window.addEventListener('beforeunload', event => { if (dirty) { event.preventDefault(); event.returnValue = ''; } });
    run(async () => { const periods = await request('Periods'); periods.forEach(p => el('period').add(new Option(p.name,p.id))); summary(); });
})();
