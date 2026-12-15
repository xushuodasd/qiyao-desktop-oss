(() => {
  'use strict';
  const number = value => typeof value === 'number' && Number.isFinite(value) && value >= 0;
  const pointsOf = entry => number(entry?.points) ? entry.points : 0;
  const entryDate = entry => {const date = new Date(entry?.at); return isNaN(date) ? null : date};
  const dayKey = date => [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');
  const count = (usage, names, thousands) => {
    for (const name of names) if (number(usage?.[name])) return usage[name];
    for (const name of thousands) if (number(usage?.[name])) return usage[name] * 1000;
    return undefined;
  };

  function mount(body, ui) {
    const {el, btn, input, status, say, title, actions, perform} = ui;
    const official = window.QyOfficialModels, app = window.QyApp;
    const note = status();
    const prefs = app.usagePreferences();
    const state = {
      entries: [], error: false, loading: true, filter: 'month',
      budget: prefs.budget > 0 ? String(prefs.budget) : '', lowBalance: String(prefs.lowBalance)
    };
    let turn = 0;
    const fmt = value => official.formatPoints(value);

    function balanceText(session, current, points) {
      if (current.checking) return '正在读取账号…';
      if (!session) return '登录后可查看七曜点数。';
      if (session.offline) return '离线会话 · 点数未知';
      if (current.balanceState === 'loading') return '正在读取七曜点数…';
      if (current.balanceState === 'error') return '点数读取失败 · 当前点数未知';
      if (points === null) return '当前空间点数未知';
      if (points === 0) return '七曜点数不足 · 0 点';
      return '可用 ' + fmt(points) + ' 七曜点数';
    }

    function balanceValue(session, current, points) {
      if (current.checking || !session || session.offline) return '—';
      if (current.balanceState === 'loading') return '…';
      if (current.balanceState === 'error' || points === null) return '—';
      return fmt(points);
    }

    function monthUsed() {
      const now = new Date();
      return state.entries.reduce((sum, entry) => {
        const date = entryDate(entry);
        return date && date.getFullYear() === now.getFullYear() && date.getMonth() === now.getMonth() ? sum + pointsOf(entry) : sum;
      }, 0);
    }

    function visibleEntries() {
      const now = new Date();
      const cutoff = new Date(now.getFullYear(), now.getMonth(), now.getDate() - 6);
      return state.entries.map(entry => ({entry, date: entryDate(entry)})).filter(item => item.date).filter(({date}) => {
        if (state.filter === 'month') return date.getFullYear() === now.getFullYear() && date.getMonth() === now.getMonth();
        if (state.filter === 'week') return date >= cutoff;
        return true;
      });
    }

    function modelName(id) {
      const model = official.state().models.find(item => item.id === id);
      return model?.displayName || id || '官方模型';
    }

    function metric(label, value) {
      const box = el('div', 'qs-usage-metric');
      box.append(el('small', '', label), el('strong', '', value));
      return box;
    }

    function label(text, control) {
      const box = el('label', 'qs-label');
      box.append(el('span', '', text), control);
      return box;
    }

    function balanceCard(session, current, pilot, points) {
      const card = el('section', 'qs-usage-card');
      const head = el('div', 'qs-usage-balance-head');
      const space = el('div', 'qs-usage-space');
      space.append(el('small', '', '当前空间'), el('strong', '', session?.user?.orgName || (session ? '当前空间' : '七曜账号')));
      const total = el('div', 'qs-usage-total');
      total.append(el('strong', 'qs-usage-number', balanceValue(session, current, points)), el('small', '', '可用点数'));
      head.append(space, total);
      card.append(head, el('p', 'qs-usage-state', balanceText(session, current, points)));
      const meta = el('div', 'qs-usage-meta');
      const reserved = pilot?.wallet?.reservedPoints;
      if (number(reserved)) meta.append(metric('冻结点数', fmt(reserved) + ' 点'));
      const expires = pilot?.expiresAt;
      if (expires) {
        const date = new Date(expires);
        if (!isNaN(date)) meta.append(metric('通行证有效期', date.toLocaleDateString('zh-CN', {year: 'numeric', month: 'long', day: 'numeric'})));
      }
      if (meta.childElementCount) card.append(meta);
      return card;
    }

    function lowAlert(session, points) {
      if (points === null || !session || session.offline) return null;
      const threshold = Math.max(0, Number(state.lowBalance) || 0);
      const empty = points === 0, low = !empty && threshold > 0 && points <= threshold;
      if (!empty && !low) return null;
      const box = el('div', 'qs-usage-alert');
      box.setAttribute('role', 'status');
      box.append(el('strong', '', empty ? '点数已用完' : '点数偏低'),
        el('span', '', empty ? '请查看网页账单或申请加额。' : '建议查看网页账单或申请加额。'));
      return box;
    }

    function budgetCard() {
      const card = el('section', 'qs-usage-card');
      card.append(el('h4', 'qs-usage-title', '本机预算'));
      const budget = input(state.budget, '0', 'number');
      budget.min = '0'; budget.step = '0.01'; budget.setAttribute('aria-label', '月预算（七曜点数）');
      budget.oninput = () => {state.budget = budget.value};
      const low = input(state.lowBalance, '1', 'number');
      low.min = '0'; low.step = '0.01'; low.setAttribute('aria-label', '低余额提醒阈值（七曜点数）');
      low.oninput = () => {state.lowBalance = low.value};
      const fields = el('div', 'qs-usage-fields');
      fields.append(label('月预算（七曜点数）', budget), label('低余额提醒阈值（七曜点数）', low));
      const save = btn('保存', () => void savePreferences(), true);
      card.append(fields, actions(save));
      const stats = el('div', 'qs-usage-stats');
      const used = monthUsed();
      stats.append(metric('本月已用', fmt(used) + ' 点'));
      const amount = Math.max(0, Number(state.budget) || 0);
      if (amount > 0) {
        const percent = Math.min(100, used / amount * 100), remain = amount - used;
        const progress = el('div', 'qs-usage-progress');
        progress.setAttribute('role', 'progressbar'); progress.setAttribute('aria-label', '本月预算进度');
        progress.setAttribute('aria-valuemin', '0'); progress.setAttribute('aria-valuemax', '100');
        progress.setAttribute('aria-valuenow', String(Math.round(percent)));
        const fill = el('span', ''); fill.style.width = percent + '%'; progress.append(fill);
        const remainText = remain >= 0 ? '剩余 ' + fmt(remain) + ' 点' : '超出 ' + fmt(-remain) + ' 点';
        const budgetStat = el('div', 'qs-usage-budget');
        budgetStat.append(metric('预算进度', Math.round(percent) + '%'), el('p', 'qs-usage-remain', remainText), progress);
        stats.append(budgetStat);
      }
      card.append(stats);
      return card;
    }

    async function savePreferences() {
      const budget = Math.max(0, Number(state.budget) || 0), lowBalance = Math.max(0, Number(state.lowBalance) || 0);
      await perform(note, '正在保存…', async () => {
        await app.saveUsagePreferences({budget, lowBalance});
        state.budget = budget > 0 ? String(budget) : '';
        state.lowBalance = String(lowBalance);
        say(note, '已保存本机预算与提醒阈值。');
        draw();
      });
    }

    function detailCard() {
      const card = el('section', 'qs-usage-card');
      const head = el('div', 'qs-usage-detail-head');
      head.append(el('h4', 'qs-usage-title', '本机消费明细'));
      const filters = el('div', 'qs-usage-filters');
      filters.setAttribute('role', 'group'); filters.setAttribute('aria-label', '筛选用量明细');
      for (const [key, text] of [['month', '本月'], ['week', '近 7 天'], ['all', '全部']]) {
        const button = btn(text, () => {state.filter = key; draw()});
        button.setAttribute('aria-pressed', String(state.filter === key));
        filters.append(button);
      }
      head.append(filters); card.append(head);
      const visible = visibleEntries();
      const total = visible.reduce((sum, item) => sum + pointsOf(item.entry), 0);
      card.append(el('p', 'qs-usage-summary', '合计 ' + fmt(total) + ' 点 · ' + visible.length + ' 次调用'));
      if (state.error) card.append(el('p', 'qs-usage-empty', '用量明细读取失败'));
      else if (state.loading && !state.entries.length) card.append(el('p', 'qs-usage-empty', '正在读取用量明细…'));
      else if (!visible.length) card.append(el('p', 'qs-usage-empty', '还没有官方模型调用记录'));
      else {
        const groups = new Map();
        for (const {entry, date} of visible) {
          const key = dayKey(date);
          let group = groups.get(key);
          if (!group) {group = {date, models: new Map()}; groups.set(key, group)}
          const id = entry?.model || '';
          let row = group.models.get(id);
          if (!row) {row = {id, count: 0, points: 0, input: undefined, output: undefined}; group.models.set(id, row)}
          row.count++; row.points += pointsOf(entry);
          const usage = entry?.usage;
          const inputTokens = count(usage, ['prompt_tokens', 'input_tokens', 'inputTokens'], ['input_tokens_1k', 'input_1k_tokens']);
          const outputTokens = count(usage, ['completion_tokens', 'output_tokens', 'outputTokens'], ['output_tokens_1k', 'output_1k_tokens']);
          if (inputTokens !== undefined) row.input = (row.input || 0) + inputTokens;
          if (outputTokens !== undefined) row.output = (row.output || 0) + outputTokens;
        }
        for (const group of [...groups.values()].sort((a, b) => b.date - a.date)) {
          const section = el('section', 'qs-usage-group');
          section.append(el('h5', 'qs-usage-date', group.date.toLocaleDateString('zh-CN', {year: 'numeric', month: 'long', day: 'numeric', weekday: 'short'})));
          for (const row of group.models.values()) {
            const item = el('div', 'qs-usage-row'), copy = el('div', 'qs-usage-row-copy'), value = el('div', 'qs-usage-row-value');
            const tokens = [];
            if (row.input !== undefined) tokens.push(fmt(row.input) + ' 输入');
            if (row.output !== undefined) tokens.push(fmt(row.output) + ' 输出');
            copy.append(el('strong', '', modelName(row.id)));
            if (tokens.length) copy.append(el('small', '', tokens.join(' / ') + ' Token'));
            value.append(el('strong', '', fmt(row.points) + ' 点'), el('small', '', row.count + ' 次调用'));
            item.append(copy, value); section.append(item);
          }
          card.append(section);
        }
      }
      card.append(el('p', 'qs-usage-footnote', '本机最多保留 1000 次调用记录，最终扣点与账单以网页为准。'));
      return card;
    }

    function creditActions(current) {
      const pilot = current.pilot, items = [];
      if (pilot?.canRequestCredit) items.push(btn('申请加额', () => perform(note, '', () => official.credits())));
      if (pilot?.canViewCreditRequests) items.push(btn('查看加额记录', () => perform(note, '', () => official.credits())));
      if (official.pilotEligibility()) items.push(btn('兑换邀请码', () => perform(note, '', () => official.redeem())));
      return items.length ? actions(...items) : null;
    }

    async function readLedger() {
      const current = ++turn;
      state.loading = true; draw();
      try {
        const data = await window.qy.call('usage.read');
        if (current !== turn || !body.isConnected) return;
        state.entries = Array.isArray(data?.entries) ? data.entries : []; state.error = false;
      } catch {
        if (current !== turn || !body.isConnected) return;
        state.entries = []; state.error = true;
      }
      state.loading = false;
      if (body.isConnected) draw();
    }

    function refresh() {
      return perform(note, '正在刷新…', async () => {
        await Promise.all([readLedger(), official.refresh({catalog: true, balance: true}).catch(() => {})]);
        if (state.error) say(note, '用量明细读取失败', true);
        else say(note, '已刷新。');
      });
    }

    function draw() {
      if (!body.isConnected) return;
      body.replaceChildren();
      title('用量与账单', '本机记录官方模型调用，最终扣点与账单以网页为准。');
      const current = official.state(), session = current.session, points = official.points();
      const billing = btn('打开网页账单', () => perform(note, '', () => official.billing()));
      billing.disabled = !session || session.offline;
      body.append(actions(btn('刷新', () => void refresh()), billing));
      body.append(balanceCard(session, current, current.pilot, points));
      const alert = lowAlert(session, points);
      if (alert) body.append(alert);
      body.append(budgetCard(), detailCard(), note);
      const extra = creditActions(current);
      if (extra) body.append(extra);
    }

    draw();
    void official.refresh({catalog: true, balance: true}).catch(() => {});
    void readLedger();
    const events = new AbortController();
    const dialog = body.closest('dialog');
    if (dialog) dialog.addEventListener('close', () => events.abort(), {once: true});
    window.addEventListener('qy:official-models', draw, {signal: events.signal});
    window.addEventListener('qy:official-settlement', () => {draw(); void readLedger()}, {signal: events.signal});
  }

  window.QyUsage = Object.freeze({mount});
})();
