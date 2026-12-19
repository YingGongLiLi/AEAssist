(() => {
  'use strict';

  const S = window.Studio;

  S.renderInspector = function () {
    const { $, t, enumLabel, escapeHtml, fmtMs, msToSecVal, secToMs, deepClone } = S;
    const sel = S.state.selected, fields = $('inspForm'), empty = $('inspEmpty');
    const inspEl = document.querySelector('.inspector');
    const sameNode = sel && S.state.lastInspSelKey && (sel.key === S.state.lastInspSelKey || (S.state._keepInspScrollOnce && sel.lane === S.state.lastInspSelKey.split(':')[0]));
    const prevScroll = inspEl ? inspEl.scrollTop : 0;
    fields.innerHTML = '';

    if (!sel) {
      S.state.lastInspSelKey = null;
      S.state._keepInspScrollOnce = false;
      $('selectedBadge').textContent = t('insp.none');
      $('btnDeleteNode').disabled = true; $('btnToggleLock').disabled = true; $('btnDeselect').style.display = 'none';
      fields.style.display = 'none'; empty.style.display = 'block';

      const ph = S.getPhaseById(S.state.activePhaseId), sched = S.getSchedule();
      const evCount = ph ? (ph.events || []).length : ((sched && sched.events) || []).length;
      const winCount = ph ? (ph.windows || []).length : ((sched && sched.segments) || []).length;
      const trCount = ph ? (ph.transitions || []).length : 0;
      const proj = S.getProjection();
      const mechList = (proj && proj.mechanicWatches) || [];
      const mechCount = mechList.filter(m => !m.phaseId || m.phaseId === S.state.activePhaseId).length;
      const uncoveredList = ((proj && proj.uncoveredEvents) || []).filter(u => !u.phaseId || u.phaseId === S.state.activePhaseId);

      let uncoveredHtml = '';
      if (uncoveredList.length > 0) {
        const itemsHtml = uncoveredList.slice(0, 8).map((u, idx) => `
          <div class="uncovered-item">
            <div><strong>${escapeHtml(u.name || u.eventId)}</strong> <span style="color:var(--muted);">(${escapeHtml(u.severity)} · ${fmtMs(u.impactAtMs)})</span></div>
            <button type="button" class="xs" data-uncov-idx="${idx}">${escapeHtml(t('btn.copySnippet'))}</button>
          </div>`).join('');
        uncoveredHtml = `
          <div class="summary-card" style="margin-top:10px;border-color:rgba(245,158,11,0.45);">
            <h3 style="color:#fde68a;">${escapeHtml(t('insp.uncoveredTitle'))} (${uncoveredList.length})</h3>
            ${itemsHtml}
          </div>`;
      }

      empty.innerHTML = `
        <div class="summary-card">
          <h3>${escapeHtml(t('insp.summaryTitle'))}: ${escapeHtml(ph ? (ph.name || ph.id) : S.state.activePhaseId)}</h3>
          <div class="summary-grid">
            <div class="summary-stat"><strong>${evCount}</strong>${escapeHtml(t('insp.events'))}</div>
            <div class="summary-stat"><strong>${winCount}</strong>${escapeHtml(t('insp.windows'))}</div>
            <div class="summary-stat"><strong>${trCount}</strong>${escapeHtml(t('insp.transitions'))}</div>
            <div class="summary-stat"><strong>${mechCount}</strong>${escapeHtml(t('insp.mits'))}</div>
          </div>
        </div>
        ${uncoveredHtml}
        <div class="summary-card" style="margin-top:10px;">
          <h3>${escapeHtml(t('insp.tipsTitle'))}</h3>
          <ul class="tips-list">
            <li>${escapeHtml(t('insp.tip1'))}</li>
            <li>${escapeHtml(t('insp.tip2'))}</li>
            <li>${escapeHtml(t('insp.tip3'))}</li>
          </ul>
        </div>`;

      empty.querySelectorAll('[data-uncov-idx]').forEach(btn => {
        btn.addEventListener('click', () => {
          const u = uncoveredList[Number(btn.dataset.uncovIdx)];
          if (u && S.copyMechanicSnippet) {
            S.copyMechanicSnippet({ ev: { id: u.eventId, name: u.name, kind: u.kind, severity: u.severity, actionId: 0 }, phaseId: u.phaseId, offsetMs: u.offsetMs });
          }
        });
      });
      return;
    }

    empty.style.display = 'none'; fields.style.display = 'flex'; $('btnDeselect').style.display = 'inline-flex';
    $('selectedBadge').textContent = sel.key;

    const makeFieldItem = (labelKey, inputEl, helpKey = null) => {
      const box = document.createElement('div'); box.className = 'field-item';
      const lblRow = document.createElement('div'); lblRow.className = 'field-lbl-row';
      const span = document.createElement('span'); span.textContent = t(labelKey);
      if (helpKey && S.attachHelp) S.attachHelp(span, helpKey, true);
      lblRow.appendChild(span);
      box.appendChild(lblRow); box.appendChild(inputEl);
      return box;
    };
    const addSingle = (labelKey, inputEl, helpKey = null, parent = fields) => parent.appendChild(makeFieldItem(labelKey, inputEl, helpKey));
    const addPair = (l1, el1, h1, l2, el2, h2, parent = fields) => {
      const row = document.createElement('div'); row.className = 'field-row-2';
      row.appendChild(makeFieldItem(l1, el1, h1)); row.appendChild(makeFieldItem(l2, el2, h2)); parent.appendChild(row);
    };
    const addCheck = (labelKey, checked, onChange, helpKey = null, parent = fields) => {
      const row = document.createElement('div'); row.className = 'field-check-row';
      const lbl = document.createElement('label'); lbl.className = 'field-check';
      const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = !!checked; cb.onchange = () => onChange(cb.checked);
      lbl.appendChild(cb);
      const txt = document.createElement('span'); txt.textContent = t(labelKey);
      if (helpKey && S.attachHelp) S.attachHelp(lbl, helpKey, true);
      lbl.appendChild(txt);
      row.appendChild(lbl);
      parent.appendChild(row);
    };
    const addAdvancedSection = () => {
      const det = document.createElement('details'); det.className = 'insp-adv';
      det.open = !!S.state.inspectorAdvOpen;
      det.addEventListener('toggle', () => { S.state.inspectorAdvOpen = det.open; });
      const sum = document.createElement('summary'); sum.textContent = t('insp.advanced');
      const inner = document.createElement('div'); inner.className = 'insp-fields';
      det.appendChild(sum); det.appendChild(inner); fields.appendChild(det);
      return inner;
    };
    const mkEnumSelect = (group, values, curVal, onChange) => {
      const s = document.createElement('select');
      for (const v of values) { const o = document.createElement('option'); o.value = v; o.textContent = enumLabel(group, v); s.appendChild(o); }
      s.value = curVal; s.onchange = () => onChange(s.value); return s;
    };
    const mkSelect = (opts, cur, onChange) => {
      const s = document.createElement('select');
      for (const item of opts) { const o = document.createElement('option'); o.value = Array.isArray(item) ? item[0] : item; o.textContent = Array.isArray(item) ? item[1] : item; s.appendChild(o); }
      s.value = cur; s.onchange = () => onChange(s.value); return s;
    };
    const mkNum = (val, step, onChange) => { const i = document.createElement('input'); i.type = 'number'; i.step = String(step || 1); i.value = String(val ?? 0); i.onchange = () => onChange(Number(i.value || 0)); return i; };
    const mkSecNum = (msVal, onChangeMs, minSec = 0) => {
      const i = document.createElement('input'); i.type = 'number'; i.step = '0.01';
      if (minSec !== null && minSec !== undefined) i.min = String(minSec);
      i.value = String(msToSecVal(msVal));
      i.onchange = () => {
        const raw = i.value.trim(), parsed = Number(raw);
        if (raw === '' || !Number.isFinite(parsed)) { i.value = String(msToSecVal(msVal)); return; }
        const clampedSec = (minSec !== null && minSec !== undefined) ? Math.max(minSec, parsed) : parsed;
        onChangeMs(secToMs(clampedSec));
      };
      return i;
    };
    const mkText = (val, onChange, ro = false) => { const i = document.createElement('input'); i.type = 'text'; i.value = val ?? ''; i.readOnly = ro; if (!ro) i.onchange = () => onChange(i.value); return i; };
    const mkPhaseSelect = (cur, onChange) => mkSelect([['global', 'global'], ...S.getPhases().map(p => [p.id, p.id])], cur || 'global', onChange);

    if (sel.lane === 'event') {
      const eventMap = S.buildEventLookup(), info = eventMap[sel.eventId];
      if (!info) { S.state.selected = null; S.renderInspector(); return; }
      const ev = info.ev, sched = S.getSchedule();
      $('btnDeleteNode').disabled = false; $('btnToggleLock').disabled = true;

      addSingle('insp.name', mkText(ev.name || '', val => { S.pushUndo(); ev.name = val.trim() || undefined; S.markEncounterDirty(); S.renderWorkspace(); }));
      addPair('insp.offsetMs', mkSecNum(ev.offsetMs || 0, valMs => {
        S.pushUndo(); const oldOff = Number(ev.offsetMs || 0); ev.offsetMs = Math.max(S.PRE_PULL_LIMIT_MS, Math.round(valMs));
        if (info.phaseRef) S.sortPhaseEventsAndSyncMitigations(info.phaseRef, ev, oldOff);
        else if (sched && Array.isArray(sched.events)) sched.events.sort((a, b) => a.offsetMs - b.offsetMs);
        S.markEncounterDirty(); S.renderWorkspace();
      }, S.PRE_PULL_LIMIT_MS / 1000), 'offsetMs',
      'insp.castMs', mkSecNum(ev.castMs || 0, valMs => { S.pushUndo(); ev.castMs = Math.max(0, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 0), null);

      addPair('insp.kind', mkEnumSelect('eventKind', S.EVENT_KINDS, ev.kind || 'Mechanic', val => { S.pushUndo(); ev.kind = val; S.markEncounterDirty(); S.renderWorkspace(); }), null,
              'insp.severity', mkEnumSelect('severity', S.SEVERITIES, ev.severity || 'Medium', val => { S.pushUndo(); ev.severity = val; S.markEncounterDirty(); S.renderWorkspace(); }), null);
      addSingle('insp.damageType', mkEnumSelect('damageType', S.DAMAGE_TYPES, ev.damageType || 'Unknown', val => { S.pushUndo(); ev.damageType = val; S.markEncounterDirty(); S.renderWorkspace(); }));

      const adv = addAdvancedSection();
      addPair('insp.id', mkText(ev.id || '', val => {
        const clean = val.trim(); if (!clean || clean === ev.id || eventMap[clean]) { S.state._keepInspScrollOnce = true; S.renderInspector(); return; }
        S.pushUndo(); ev.id = clean;
        S.state._keepInspScrollOnce = true;
        S.state.selected = { lane: 'event', phaseId: info.phaseId, eventId: clean, key: `event:${clean}` };
        S.markEncounterDirty(); S.renderWorkspace();
      }), null, 'insp.actionId', mkNum(ev.actionId || 0, 1, val => { S.pushUndo(); ev.actionId = Math.max(0, Math.round(val)); S.markEncounterDirty(); S.renderWorkspace(); }), null, adv);
      addPair('insp.impactMs', mkSecNum(ev.impactOffsetMs ?? ev.castMs ?? 0, valMs => { S.pushUndo(); ev.impactOffsetMs = Math.max(0, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 0), 'impactMs',
              'insp.tags', mkText(Array.isArray(ev.tags) ? ev.tags.join(', ') : '', val => { S.pushUndo(); const tags = val.split(',').map(s => s.trim()).filter(Boolean); if (tags.length > 0) ev.tags = tags; else delete ev.tags; S.markEncounterDirty(); S.renderWorkspace(); }), null, adv);
      addCheck('insp.skippable', !!ev.skippable, chk => { S.pushUndo(); if (chk) ev.skippable = true; else delete ev.skippable; S.markEncounterDirty(); S.renderWorkspace(); }, 'skippable', adv);
    } else if (sel.lane === 'window') {
      $('btnDeleteNode').disabled = false; $('btnToggleLock').disabled = true;
      const sched = S.getSchedule(), ph = sel.phaseId !== 'global' ? S.getPhaseById(sel.phaseId) : null;
      const w = ph ? (ph.windows || [])[sel.index] : ((sched && sched.segments) || [])[sel.index];
      if (!w) { S.state.selected = null; S.renderInspector(); return; }
      addSingle('insp.windowType', mkEnumSelect('windowKind', S.WINDOW_KINDS, S.WINDOW_KINDS.includes(w.window) ? w.window : 'untargetable', val => { S.pushUndo(); w.window = val; S.markEncounterDirty(); S.renderWorkspace(); }));
      if (ph) {
        addPair('insp.offsetMs', mkSecNum(w.offsetMs || 0, valMs => { S.pushUndo(); w.offsetMs = Math.max(0, Math.round(valMs)); S.sortPhaseWindows(ph); sel.index = ph.windows.indexOf(w); sel.key = `window:${ph.id}:${sel.index}`; S.state._keepInspScrollOnce = true; S.markEncounterDirty(); S.renderWorkspace(); }, 0), 'offsetMs',
                'insp.durationMs', mkSecNum(w.durationMs || 1000, valMs => { S.pushUndo(); w.durationMs = Math.max(100, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 0.1), null);
        const adv = addAdvancedSection();
        addPair('insp.phase', mkText(ph.id, () => {}, true), null, 'insp.targetId', mkText(w.targetId || '', val => { S.pushUndo(); if (val.trim()) w.targetId = val.trim(); else delete w.targetId; S.markEncounterDirty(); S.renderWorkspace(); }), null, adv);
      } else {
        addPair('insp.startMs', mkSecNum(w.startMs || 0, valMs => { S.pushUndo(); w.startMs = Math.max(0, Math.round(valMs)); if (w.endMs <= w.startMs) w.endMs = w.startMs + 1000; sched.segments.sort((a, b) => a.startMs - b.startMs); sel.index = sched.segments.indexOf(w); sel.key = `window:global:${sel.index}`; S.state._keepInspScrollOnce = true; S.markEncounterDirty(); S.renderWorkspace(); }, 0), null,
                'insp.endMs', mkSecNum(w.endMs || 1000, valMs => { S.pushUndo(); w.endMs = Math.max(w.startMs + 100, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 0.1), null);
      }
    } else if (sel.lane === 'transition') {
      $('btnDeleteNode').disabled = false; $('btnToggleLock').disabled = true;
      const ph = S.getPhaseById(sel.phaseId), tr = ph && (ph.transitions || [])[sel.index];
      if (!ph || !tr) { S.state.selected = null; S.renderInspector(); return; }
      addPair('insp.targetPhase', mkSelect(S.getPhases().map(p => [p.id, p.id]), tr.targetPhaseId, val => { S.pushUndo(); tr.targetPhaseId = val; S.markEncounterDirty(); S.renderWorkspace(); }), null,
              'insp.priority', mkNum(tr.priority ?? 0, 1, val => { S.pushUndo(); tr.priority = Math.round(val); S.markEncounterDirty(); S.renderWorkspace(); }), 'priority');
      const trig = tr.trigger || { kind: 'time', atMs: 60000 }, curKind = String(trig.kind || 'time').toLowerCase();
      addSingle('insp.trigKind', mkEnumSelect('trigKind', S.TRIGGER_KINDS, S.TRIGGER_KINDS.includes(curKind) ? curKind : 'time', nk => {
        S.pushUndo();
        if (nk === 'time') tr.trigger = { kind: 'time', atMs: 60000 };
        else if (nk === 'hp-below') tr.trigger = { kind: 'hp-below', hpPercent: 50 };
        else if (nk === 'ability-cast' || nk === 'action-effect') tr.trigger = { kind: nk, actionId: 1000 };
        else if (nk === 'actor-spawn') tr.trigger = { kind: 'actor-spawn', nameId: 1000 };
        else if (nk === 'targetable-changed') tr.trigger = { kind: 'targetable-changed', targetable: true };
        else if (nk === 'voice-line') tr.trigger = { kind: 'voice-line', text: 'Phase' };
        else if (nk === 'variable') tr.trigger = { kind: 'variable', variableName: 'flag', variableValue: '1' };
        else tr.trigger = { kind: nk, children: [trig.kind && trig.kind !== 'all' && trig.kind !== 'any' ? deepClone(trig) : { kind: 'hp-below', hpPercent: 50 }] };
        S.markEncounterDirty(); S.renderWorkspace();
      }), 'trigKind');

      if (curKind === 'time') addSingle('insp.offsetMs', mkSecNum(trig.atMs || 0, valMs => { S.pushUndo(); trig.atMs = Math.max(0, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 0), 'offsetMs');
      else if (curKind === 'hp-below' || curKind === 'hpbelow') addSingle('insp.hpPct', mkNum(trig.hpPercent ?? 50, 1, val => { S.pushUndo(); trig.hpPercent = Math.max(0, Math.min(100, val)); S.markEncounterDirty(); S.renderWorkspace(); }));
      else if (curKind === 'ability-cast' || curKind === 'abilitycast' || curKind === 'action-effect' || curKind === 'actioneffect') addSingle('insp.actionId', mkNum(trig.actionId || 0, 1, val => { S.pushUndo(); trig.actionId = Math.max(1, Math.round(val)); S.markEncounterDirty(); S.renderWorkspace(); }));
      else if (curKind === 'actor-spawn' || curKind === 'actorspawn') addSingle('insp.nameId', mkNum(trig.nameId || 0, 1, val => { S.pushUndo(); trig.nameId = Math.max(0, Math.round(val)); S.markEncounterDirty(); S.renderWorkspace(); }));
      else if (curKind === 'targetable-changed' || curKind === 'targetablechanged') addCheck('insp.targetableChk', !!trig.targetable, chk => { S.pushUndo(); trig.targetable = chk; S.markEncounterDirty(); S.renderWorkspace(); });
      else if (curKind === 'voice-line' || curKind === 'voiceline') addSingle('insp.voiceTxt', mkText(trig.text || '', val => { S.pushUndo(); trig.text = val; S.markEncounterDirty(); S.renderWorkspace(); }));
      else if (curKind === 'variable') addPair('insp.varName', mkText(trig.variableName || '', v => { S.pushUndo(); trig.variableName = v; S.markEncounterDirty(); S.renderWorkspace(); }), null, 'insp.varVal', mkText(trig.variableValue || '', v => { S.pushUndo(); trig.variableValue = v; S.markEncounterDirty(); S.renderWorkspace(); }), null);
      else {
        const ta = document.createElement('textarea'); ta.style.minHeight = '90px'; ta.style.fontFamily = 'Consolas, monospace';
        ta.value = JSON.stringify(trig, null, 2);
        ta.onchange = () => { try { S.pushUndo(); tr.trigger = JSON.parse(ta.value); S.markEncounterDirty(); S.renderWorkspace(); } catch (e) { S.showToast(t('toast.jsonErr') + e.message, 'err'); } };
        addSingle('insp.trigKind', ta);
      }
      const jumpBtn = document.createElement('button'); jumpBtn.type = 'button'; jumpBtn.textContent = `${t('insp.jumpToTarget')} (${tr.targetPhaseId})`;
      jumpBtn.onclick = () => S.switchToPhase(tr.targetPhaseId); fields.appendChild(jumpBtn);
    } else if (sel.lane === 'phase') {
      const ph = S.getPhaseById(sel.phaseId), phases = S.getPhases(), sched = S.getSchedule();
      if (!ph || !sched) { S.state.selected = null; S.renderInspector(); return; }
      $('btnDeleteNode').disabled = phases.length <= 1; $('btnToggleLock').disabled = true;

      addPair('insp.id', mkText(ph.id, val => {
        const clean = val.trim(); if (!clean || clean === ph.id || S.getPhaseById(clean)) { S.state._keepInspScrollOnce = true; S.renderInspector(); return; }
        S.pushUndo(); const oldId = ph.id; ph.id = clean;
        if (sched.phaseGraph.initialPhaseId === oldId) sched.phaseGraph.initialPhaseId = clean;
        for (const ev of (ph.events || [])) { if (ev.phaseId === oldId) ev.phaseId = clean; }
        for (const other of phases) { for (const tr of (other.transitions || [])) { if (tr.targetPhaseId === oldId) tr.targetPhaseId = clean; } }
        S.state._keepInspScrollOnce = true;
        S.state.activePhaseId = clean; S.state.selected = { lane: 'phase', phaseId: clean, key: `phase:${clean}` };
        S.markEncounterDirty(); S.renderWorkspace();
      }), null, 'insp.name', mkText(ph.name || '', val => { S.pushUndo(); ph.name = val.trim() || undefined; S.markEncounterDirty(); S.renderWorkspace(); }), null);

      const isInit = sched.phaseGraph.initialPhaseId === ph.id;
      const initBtn = document.createElement('button'); initBtn.type = 'button'; initBtn.disabled = isInit;
      initBtn.textContent = isInit ? t('insp.alreadyInitial') : t('insp.initialBtn');
      initBtn.onclick = () => { S.pushUndo(); sched.phaseGraph.initialPhaseId = ph.id; S.markEncounterDirty(); S.renderWorkspace(); };
      fields.appendChild(initBtn);

      const adv = addAdvancedSection();
      addSingle('insp.encLen', mkSecNum(sched.lengthMs || 180000, valMs => { S.pushUndo(); sched.lengthMs = Math.max(10000, Math.round(valMs)); S.markEncounterDirty(); S.renderWorkspace(); }, 10), null, adv);
      addCheck('insp.reentrant', !!ph.reentrant, chk => { S.pushUndo(); if (chk) ph.reentrant = true; else delete ph.reentrant; S.markEncounterDirty(); S.renderWorkspace(); }, 'reentrant', adv);
    } else if (sel.lane === 'script') {
      $('btnDeleteNode').disabled = false; $('btnToggleLock').disabled = true;
      const sc = S.state.scripts[sel.index]; addSingle('insp.scriptPath', mkText(sc ? sc.relativePath : '', () => {}, true));
    } else if (sel.lane === 'burst' || sel.lane === 'mechanic' || sel.lane === 'reactive') {
      $('btnDeleteNode').disabled = true; $('btnToggleLock').disabled = true;
      const item = S.getProjectionItem(sel);
      if (!item) { S.state.selected = null; S.renderInspector(); return; }

      const roBanner = document.createElement('div');
      roBanner.className = 'insp-ro-banner';
      roBanner.textContent = t('insp.roBanner');
      fields.appendChild(roBanner);

      const addKvBox = pairs => {
        const filteredPairs = pairs.filter(([, v]) => v !== null && v !== undefined && v !== '');
        if (filteredPairs.length === 0) return;
        const box = document.createElement('div'); box.className = 'insp-kv';
        for (const [k, v] of filteredPairs) {
          const r = document.createElement('div'); r.className = 'insp-kv-row';
          r.innerHTML = `<span class="insp-kv-k">${escapeHtml(k)}</span><span class="insp-kv-v">${escapeHtml(String(v))}</span>`;
          box.appendChild(r);
        }
        fields.appendChild(box);
      };

      const addSpanButton = (labelKey, span, prefixText = '') => {
        if (!span || !span.filePath) return;
        const btn = document.createElement('button');
        btn.type = 'button'; btn.className = 'insp-code-link';
        const spanText = S.formatSourceSpanFull(span);
        btn.textContent = prefixText ? `${prefixText} (${spanText})` : spanText;
        btn.onclick = () => { if (S.highlightScriptSpan) S.highlightScriptSpan(span, true); };
        addSingle(labelKey, btn);
      };

      const addChipGroup = (labelKey, items) => {
        if (!Array.isArray(items) || items.length === 0) return;
        const wrap = document.createElement('div'); wrap.className = 'insp-chip-list';
        for (const text of items) {
          const sp = document.createElement('span'); sp.className = 'insp-chip'; sp.textContent = text;
          wrap.appendChild(sp);
        }
        addSingle(labelKey, wrap);
      };

      const formatCmd = cmd => {
        const args = (cmd.args || []).map(a => `${a.name}: ${a.value ?? a.kind}`).join(', ');
        return args ? `${cmd.commandName}(${args})` : cmd.commandName;
      };

      if (sel.lane === 'burst') {
        addKvBox([
          [t('insp.mode'), S.enumLabel('burstMode', item.mode || 'allowed')],
          [t('insp.phase'), item.phaseId],
          [t('insp.burstLocal'), `${fmtMs(item.startMs)} ~ ${fmtMs(item.endMs)} (${S.fmtSec(Number(item.endMs || 0) - Number(item.startMs || 0))})`],
          [t('insp.globalStart'), `${fmtMs(item.nominalStartMs)} ~ ${fmtMs(item.nominalEndMs)}`],
        ]);
        addSpanButton('insp.sourceLoc', item.sourceSpan);
      } else if (sel.lane === 'mechanic') {
        const evTitle = item.eventName || item.eventId || (item.actionId ? `#${item.actionId}` : '-');
        const cmdArgs = (item.directCommandArgs || []).map(a => `${a.name}=${a.value ?? a.kind}`).join(', ');
        addKvBox([
          [t('insp.name'), evTitle],
          [t('insp.id'), item.eventId || (item.actionId ? `actionId:${item.actionId}` : '')],
          [t('insp.kind'), [item.kind, item.damageType, item.severity].filter(Boolean).join(' / ')],
          [t('insp.phase'), item.phaseId],
          [t('insp.anchor'), `${item.anchor} · ${t('insp.leadMs')} ${S.fmtSec(item.leadMs || 0)}`],
          [t('insp.mitTrigLocal'), item.triggerOffsetMs != null ? `${fmtMs(item.triggerOffsetMs)} (win ${S.fmtSec(item.windowMs || 0)})` : '-'],
          [t('insp.actionKind'), item.isConditional ? `⚡ ${item.actionKind} (${item.handlerMethodName || 'C#'})` : item.actionKind],
          [t('insp.directCmd'), item.directCommand ? (cmdArgs ? `${item.directCommand}(${cmdArgs})` : item.directCommand) : ''],
          [t('insp.confirmKey'), item.confirmActionKey ? `${item.confirmActionKey} (${S.fmtSec(item.confirmTimeoutMs || 0)}${item.confirmPhaseBound ? ', phaseBound' : ''})` : ''],
          ['Mutation', item.mutationKey || ''],
          ['Hotkey', item.hotkeyKey || ''],
          ['HoldBurst', item.holdBurstMaxDurationMs != null ? `${S.fmtSec(item.holdBurstMaxDurationMs)}${item.holdBurstPhaseBound ? ' (phaseBound)' : ''}` : ''],
          [t('insp.cooldown'), item.cooldownMs ? S.fmtSec(item.cooldownMs) : ''],
          [t('insp.note'), item.note || ''],
        ]);
        addChipGroup('insp.extractedCmds', (item.extractedCommands || []).map(formatCmd));
        addChipGroup('insp.extractedMuts', item.extractedMutations || []);
        addChipGroup('insp.extractedHotkeys', item.extractedHotkeys || []);
        addSpanButton('insp.sourceLoc', item.sourceSpan);
        if (item.handlerMethodSpan) {
          addSpanButton('insp.handlerSpan', item.handlerMethodSpan, item.handlerMethodName || 'Handler');
        }
      } else if (sel.lane === 'reactive') {
        const cmdDisp = item.directCommand
          ? (() => { const n = S.getSkillDisplayName(item.directCommand, 'command'); return n && n !== item.directCommand ? `${n} [${item.directCommand}]` : item.directCommand; })()
          : '';
        addKvBox([
          [t('insp.kind'), S.isPrePullWatch(item) ? `${item.kind} (pre)` : item.kind],
          [t('insp.phase'), S.isPrePullWatch(item) ? 'pre' : item.phaseId],
          [t('insp.offsetMs'), `${fmtMs(item.offsetMs)} (win ${S.fmtSec(item.windowMs || 0)})`],
          [t('insp.triggerSummary'), item.triggerSummary],
          [t('insp.actionKind'), item.isConditional ? `⚡ ${item.actionKind} (${item.handlerMethodName || 'C#'})` : item.actionKind],
          [t('insp.directCmd'), cmdDisp],
          [t('insp.cooldown'), item.cooldownMs ? S.fmtSec(item.cooldownMs) : ''],
          [t('insp.note'), item.note || ''],
        ]);
        addChipGroup('insp.extractedCmds', (item.extractedCommands || []).map(formatCmd));
        addChipGroup('insp.extractedMuts', item.extractedMutations || []);
        addChipGroup('insp.extractedHotkeys', item.extractedHotkeys || []);
        addSpanButton('insp.sourceLoc', item.sourceSpan);
        if (item.handlerMethodSpan) {
          addSpanButton('insp.handlerSpan', item.handlerMethodSpan, item.handlerMethodName || 'Handler');
        }
      }
    } else {
      S.state.selected = null; S.renderInspector(); return;
    }

    S.state.lastInspSelKey = sel.key;
    S.state._keepInspScrollOnce = false;
    if (inspEl) inspEl.scrollTop = sameNode ? prevScroll : 0;
  };

  S.addNewPhase = function () {
    if (!S.state.encounterDoc) return;
    S.pushUndo();
    if (!S.state.encounterDoc.schedule) S.state.encounterDoc.schedule = { lengthMs: 180000 };
    if (!S.state.encounterDoc.schedule.phaseGraph) {
      S.state.encounterDoc.schedule.phaseGraph = { initialPhaseId: 'P1', phases: [{ id: 'P1', name: 'P1', events: S.state.encounterDoc.schedule.events || [], transitions: [] }] };
      delete S.state.encounterDoc.schedule.events;
    }
    const phases = S.state.encounterDoc.schedule.phaseGraph.phases;
    let idx = phases.length + 1; while (phases.some(p => p.id === `P${idx}`)) idx++;
    const newId = `P${idx}`;
    phases.push({ id: newId, name: newId, events: [], transitions: [] });
    S.state.activePhaseId = newId; S.state.viewMode = 'phase'; S.state.selectedPathIndex = -1;
    S.state.selected = { lane: 'phase', phaseId: newId, key: `phase:${newId}` };
    S.markEncounterDirty(); S.renderWorkspace(); S.showToast(S.t('toast.added'), 'ok');
  };

  S.addNodeByKind = function (kind, explicitLocalMs, explicitPhaseId) {
    const pid = explicitPhaseId || S.state.activePhaseId, activePh = S.getPhaseById(pid), sched = S.getSchedule();
    if (kind === 'transition') {
      if (!activePh) return; S.pushUndo(); if (!Array.isArray(activePh.transitions)) activePh.transitions = [];
      const other = S.getPhases().find(p => p.id !== activePh.id) || activePh;
      activePh.transitions.push({ targetPhaseId: other.id, priority: 10, trigger: { kind: 'time', atMs: explicitLocalMs ?? (S.state.nominalDurations[activePh.id] || 60000) } });
      const idx = activePh.transitions.length - 1;
      S.state.selected = { lane: 'transition', phaseId: activePh.id, index: idx, key: `transition:${activePh.id}:${idx}` };
      S.markEncounterDirty(); S.renderWorkspace(); S.showToast(S.t('toast.added'), 'ok'); return;
    }
    if (kind === 'event') {
      if (!S.state.encounterDoc) return; S.pushUndo();
      const targetArr = activePh ? (activePh.events || (activePh.events = [])) : (sched.events || (sched.events = []));
      const newOff = explicitLocalMs === undefined
        ? (targetArr.length > 0 ? Number(targetArr[targetArr.length - 1].offsetMs || 0) + 10000 : 10000)
        : Math.max(S.PRE_PULL_LIMIT_MS, Math.round(explicitLocalMs));
      const prefix = (activePh ? activePh.id : 'ev').toLowerCase().replace(/[^a-z0-9]/g, ''), eventMap = S.buildEventLookup();
      let n = targetArr.length + 1; while (eventMap[`${prefix}-ev-${n}`]) n++;
      const newEv = { id: `${prefix}-ev-${n}`, offsetMs: newOff, actionId: 10000, name: 'New Mechanic', castMs: 4000, kind: 'Raidwide', damageType: 'Magical', severity: 'High' };
      if (activePh) newEv.phaseId = activePh.id;
      targetArr.push(newEv);
      if (activePh) S.sortPhaseEventsAndSyncMitigations(activePh); else targetArr.sort((a, b) => a.offsetMs - b.offsetMs);
      S.state.selected = { lane: 'event', phaseId: pid, eventId: newEv.id, key: `event:${newEv.id}` };
      S.markEncounterDirty(); S.renderWorkspace(); S.showToast(S.t('toast.added'), 'ok'); return;
    }
    if (kind === 'window') {
      if (!S.state.encounterDoc) return; S.pushUndo();
      if (activePh) {
        if (!Array.isArray(activePh.windows)) activePh.windows = [];
        const newOff = explicitLocalMs ?? (activePh.windows.length > 0 ? Number(activePh.windows[activePh.windows.length - 1].offsetMs || 0) + Number(activePh.windows[activePh.windows.length - 1].durationMs || 0) + 5000 : 10000);
        const w = { offsetMs: newOff, durationMs: 8000, window: 'untargetable' };
        activePh.windows.push(w); S.sortPhaseWindows(activePh);
        const idx = activePh.windows.indexOf(w);
        S.state.selected = { lane: 'window', phaseId: activePh.id, index: idx, key: `window:${activePh.id}:${idx}` };
      } else {
        if (!Array.isArray(sched.segments)) sched.segments = [];
        const newStart = explicitLocalMs ?? (sched.segments.length > 0 ? Number(sched.segments[sched.segments.length - 1].endMs || 0) + 5000 : 10000);
        const seg = { startMs: newStart, endMs: newStart + 8000, window: 'untargetable' };
        sched.segments.push(seg); const idx = sched.segments.indexOf(seg);
        S.state.selected = { lane: 'window', phaseId: 'global', index: idx, key: `window:global:${idx}` };
      }
      S.markEncounterDirty(); S.renderWorkspace(); S.showToast(S.t('toast.added'), 'ok'); return;
    }
  };

  S.deleteSelectedNode = function () {
    const sel = S.state.selected; if (!sel) return;
    if (!['event', 'window', 'transition', 'phase', 'script'].includes(sel.lane)) return;
    S.pushUndo();
    let scriptRemoved = false;
    if (sel.lane === 'event') {
      const info = S.buildEventLookup()[sel.eventId], sched = S.getSchedule();
      if (info && info.phaseRef && Array.isArray(info.phaseRef.events)) { const i = info.phaseRef.events.indexOf(info.ev); if (i >= 0) info.phaseRef.events.splice(i, 1); }
      else if (info && sched && Array.isArray(sched.events)) { const i = sched.events.indexOf(info.ev); if (i >= 0) sched.events.splice(i, 1); }
      S.markEncounterDirty();
    } else if (sel.lane === 'window') {
      const sched = S.getSchedule(), ph = sel.phaseId !== 'global' ? S.getPhaseById(sel.phaseId) : null;
      if (ph && Array.isArray(ph.windows)) ph.windows.splice(sel.index, 1); else if (sched && Array.isArray(sched.segments)) sched.segments.splice(sel.index, 1);
      S.markEncounterDirty();
    } else if (sel.lane === 'transition') {
      const ph = S.getPhaseById(sel.phaseId); if (ph && Array.isArray(ph.transitions)) ph.transitions.splice(sel.index, 1); S.markEncounterDirty();
    } else if (sel.lane === 'phase') {
      const sched = S.getSchedule(), phases = S.getPhases();
      if (phases.length > 1) {
        const idx = phases.findIndex(p => p.id === sel.phaseId);
        if (idx >= 0) {
          phases.splice(idx, 1);
          for (const p of phases) p.transitions = (p.transitions || []).filter(tr => tr.targetPhaseId !== sel.phaseId);
          if (sched.phaseGraph.initialPhaseId === sel.phaseId) sched.phaseGraph.initialPhaseId = phases[0].id;
          S.state.activePhaseId = sched.phaseGraph.initialPhaseId; S.markEncounterDirty();
        }
      }
    } else if (sel.lane === 'script') { const sc = S.state.scripts[sel.index]; if (sc) S.removeScriptByPath(sc.relativePath); scriptRemoved = true; S.markJobDirty(); }
    S.state.selected = null; S.renderWorkspace(); if (scriptRemoved) S.renderScriptsTab(); S.showToast(S.t('toast.deleted'), 'ok');
  };

  S.toggleLockSelected = function () { };

  S.nudgeSelectedMs = function (deltaMs) {
    const sel = S.state.selected; if (!sel) return;
    if (sel.lane === 'event') {
      const info = S.buildEventLookup()[sel.eventId]; if (!info) return;
      S.pushUndo(); const oldOff = Number(info.ev.offsetMs || 0); info.ev.offsetMs = Math.max(S.PRE_PULL_LIMIT_MS, oldOff + deltaMs);
      if (info.phaseRef) S.sortPhaseEventsAndSyncMitigations(info.phaseRef, info.ev, oldOff);
      else if (S.getSchedule()?.events) S.getSchedule().events.sort((a, b) => a.offsetMs - b.offsetMs);
      S.markEncounterDirty();
    } else if (sel.lane === 'window') {
      const ph = sel.phaseId !== 'global' ? S.getPhaseById(sel.phaseId) : null, sched = S.getSchedule(), w = ph ? (ph.windows || [])[sel.index] : ((sched && sched.segments) || [])[sel.index];
      if (!w) return; S.pushUndo();
      if (ph) { w.offsetMs = Math.max(0, Number(w.offsetMs || 0) + deltaMs); S.sortPhaseWindows(ph); sel.index = ph.windows.indexOf(w); sel.key = `window:${ph.id}:${sel.index}`; }
      else { const d = Number(w.endMs) - Number(w.startMs); w.startMs = Math.max(0, Number(w.startMs) + deltaMs); w.endMs = w.startMs + d; sched.segments.sort((a, b) => a.startMs - b.startMs); sel.index = sched.segments.indexOf(w); sel.key = `window:global:${sel.index}`; }
      S.markEncounterDirty();
    } else return;
    S.renderWorkspace();
  };
})();
