// 适配器层：v1 只实现 packy，预留 custom 扩展点

const TOKEN_PER_YUAN = 500000;
const FETCH_TIMEOUT_MS = 15000;

export const adapters = {
  packy: {
    id: 'packy',
    name: 'packy',
    async fetchUsage({ baseUrl, secret, fetchImpl }) {
      const doFetch = fetchImpl || fetch;
      const url = String(baseUrl || '').replace(/\/+$/, '') + '/api/usage/token/';
      let res;
      try {
        res = await doFetch(url, {
          method: 'GET',
          headers: {
            Authorization: `Bearer ${secret}`,
            Accept: 'application/json',
          },
          signal: AbortSignal.timeout(FETCH_TIMEOUT_MS),
        });
      } catch (error) {
        if (error && (error.name === 'TimeoutError' || error.name === 'AbortError')) {
          return { ok: false, err: '请求超时（15 秒）' };
        }
        return { ok: false, err: (error && error.message) || String(error) };
      }

      let payload = null;
      try {
        payload = await res.json();
      } catch {
        payload = null;
      }

      if (!res.ok || !payload || payload.code !== true) {
        const message =
          (payload && payload.error && payload.error.message) ||
          (payload && payload.message) ||
          'HTTP ' + res.status;
        const err = message === 'HTTP ' + res.status ? message : 'HTTP ' + res.status + ' ' + message;
        // 额度用尽是正常业务状态（令牌额度耗尽），单独标记 exhausted，不按采样失败处理
        const exhausted = /额度已用尽|RemainQuota\s*=\s*-/.test(String(message));
        return { ok: false, exhausted, err };
      }

      const data = payload.data || {};
      const granted = Number(data.total_granted) || 0;
      const available = Number(data.total_available) || 0;
      return {
        ok: true,
        used: (granted - available) / TOKEN_PER_YUAN,
        total: granted / TOKEN_PER_YUAN,
        periodStart: data.quota_period_start || null,
        resetPeriod: data.quota_reset_period || null,
        err: null,
      };
    },
  },
  // custom: 预留，v1 不做 UI
};
