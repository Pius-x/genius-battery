// 今日上限相关的纯函数（当日曲线参考线）

// 含今天（今天为工作日则包含今天）到月底的剩余工作日数；仅按周一至周五计，不考虑节假日/调休
// 例：2026-12-18（周五）→ 10（12-18 及之后到 12-31 的周一至周五）
// 例：2026-12-19（周六）→ 9（从 12-21 起）
export function workdaysFromToday(date = new Date()) {
  const y = date.getFullYear();
  const m = date.getMonth() + 1;
  const today = date.getDate();
  const lastDay = new Date(y, m, 0).getDate();
  let left = 0;
  for (let d = today; d <= lastDay; d++) {
    const wd = new Date(y, m - 1, d).getDay();
    if (wd >= 1 && wd <= 5) left++;
  }
  return left;
}

// 今日上限（滚动版）=（当前剩余额度 + 今日已用）÷ 含今天剩余工作日数
// 「剩余 + 今日已用」= 今天开始前的余额，同一天内不变 → 今日上限当天固定；
// 跨天时按最新余额与剩余工作日数重算。
export function expectedDaily(rec, date = new Date()) {
  if (!rec || rec.exhausted === true || !(rec.total > 0)) return null;
  // 采样失败但保留了上次成功读数（used / pct 仍在）时仍按旧读数算，不因失败把参考线弄没
  if (rec.ok !== true && !(typeof rec.used === 'number' && typeof rec.pct === 'number')) return null;
  const workdaysLeft = workdaysFromToday(date);
  if (workdaysLeft <= 0) return null;
  const remain = typeof rec.remain === 'number' ? Math.max(0, rec.remain) : Math.max(0, rec.total - rec.used);
  const today = typeof rec.today === 'number' ? Math.max(0, rec.today) : 0;
  return { daily: (remain + today) / workdaysLeft, workdaysLeft };
}

// 当日曲线参考线可见性：只在「当天用量的尺度已到该层级」时展示，
// 即按当天累计消耗算出的 Y 轴上限 ymax 已覆盖今日上限时返回，否则返回 null。
// 这样低消耗时不会为了画参考线而拉大 Y 轴、压扁曲线变化。
export function visibleExpectedDaily(rec, ymax, date = new Date()) {
  const exp = expectedDaily(rec, date);
  if (!exp || !(exp.daily > 0)) return null;
  if (!(typeof ymax === 'number' && Number.isFinite(ymax)) || exp.daily > ymax) return null;
  return exp;
}
