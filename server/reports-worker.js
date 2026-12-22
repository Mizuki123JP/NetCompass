// お知らせサーバー（Cloudflare Worker）に追加する、匿名レポートの受け口。
// 準備: KV 名前空間を作り、変数名 REPORTS でこの Worker にバインドする。
// fetch の先頭に:  if (new URL(request.url).pathname === "/api/reports") return handleReport(request, env);
// 誰でも送れる受け口なので、回数制限（REPORT_LIMIT）も必ず設定する。無いあいだは 503 を返して受け付けない。
// wrangler.toml に次を足す（namespace_id は、アカウント内で重ならない好きな整数。wrangler 4.36.0 以降）:
//   [[ratelimits]]
//   name = "REPORT_LIMIT"
//   namespace_id = "1001"
//     [ratelimits.simple]
//     limit = 5
//     period = 60
// 制限は Cloudflare の拠点ごとで、おおよその値（IP アドレスは数えるのに使うだけで、保存しない）。
const MAX_REPORT_BYTES = 512 * 1024;

// 上限を超えた時点で読むのをやめる（全部読んでから大きさを調べない）
async function readLimited(request) {
  if (Number(request.headers.get("content-length")) > MAX_REPORT_BYTES) return null;
  const chunks = [];
  let total = 0;
  if (request.body) {
    for await (const chunk of request.body) {
      total += chunk.byteLength;
      if (total > MAX_REPORT_BYTES) return null;
      chunks.push(chunk);
    }
  }
  return new Blob(chunks).text();
}

async function handleReport(request, env) {
  if (request.method !== "POST") return new Response(null, { status: 405 });
  if (!env.REPORT_LIMIT) return new Response(null, { status: 503 });
  const { success } = await env.REPORT_LIMIT.limit({ key: request.headers.get("cf-connecting-ip") ?? "unknown" });
  if (!success) return new Response(null, { status: 429 });
  const body = await readLimited(request);
  if (body === null) return new Response(null, { status: 413 });
  let data;
  try { data = JSON.parse(body); } catch { return new Response(null, { status: 400 }); }
  if (data?.app !== "NetCompass" || !Array.isArray(data.reports)) return new Response(null, { status: 400 });
  const key = `report:${new Date().toISOString()}:${crypto.randomUUID()}`;
  await env.REPORTS.put(key, JSON.stringify(data), { expirationTtl: 60 * 60 * 24 * 90 });
  return new Response(null, { status: 204 });
}
