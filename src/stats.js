// 工作日与预期日耗相关的纯函数（当日曲线参考线）

// 当月工作日（仅按周一至周五计，不考虑节假日/调休）
// elapsed 含当天，口径同「第 14/23 个工作日」→ 12/18 为 elapsed=14, left=9
export function workdaysInMonth(date = new Date()) {
  const y = date.getFullYear();
  const m = date.getMonth() + 1;
  const today = date.getDate();
  const lastDay = new Date(y, m, 0).getDate();
  let total = 0;
  let elapsed = 0;
  for (let d = 1; d <= lastDay; d++) {
    const wd = new Date(y, m - 1, d).getDay();
    if (wd >= 1 && wd <= 5) {
      total++;
      if (d <= today) elapsed++;
    }
  }
  return { total, elapsed, left: Math.max(0, total - elapsed) };
}

// 预期日耗 = 当前剩余额度 ÷ 当月剩余工作日数
export function expectedDaily(rec, date = new Date()) {
  if (!rec || rec.ok !== true || rec.exhausted === true || !(rec.total > 0)) return null;
  const wd = workdaysInMonth(date);
  if (wd.left <= 0) return null;
  const remain = typeof rec.remain === 'number' ? rec.remain : Math.max(0, rec.total - rec.used);
  return { daily: Math.max(0, remain) / wd.left, workdaysLeft: wd.left };
}

// 当日曲线预期线可见性：只在「当天用量的尺度已到该层级」时展示，
// 即按当天累计消耗算出的 Y 轴上限 ymax 已覆盖预期日耗时返回预期信息，否则返回 null。
// 这样低消耗时不会为了画预期线而拉大 Y 轴、压扁曲线变化。
export function visibleExpectedDaily(rec, ymax, date = new Date()) {
  const exp = expectedDaily(rec, date);
  if (!exp || !(exp.daily > 0)) return null;
  if (!(typeof ymax === 'number' && Number.isFinite(ymax)) || exp.daily > ymax) return null;
  return exp;
}
