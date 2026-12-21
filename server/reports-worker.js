// お知らせサーバー（Cloudflare Worker）に追加する、匿名レポートの受け口。
// 準備: KV 名前空間を作り、変数名 REPORTS でこの Worker にバインドする。
// fetch の先頭に:  if (new URL(request.url).pathname === "/api/reports") return handleReport(request, env);
// 誰でも送れる受け口なので、Cloudflare 側でレート制限も設定すること。
async function handleReport(request, env) {
  if (request.method !== "POST") return new Response(null, { status: 405 });
  const body = await request.arrayBuffer();
  if (body.byteLength > 512 * 1024) return new Response(null, { status: 413 });
  let data;
  try { data = JSON.parse(new TextDecoder().decode(body)); } catch { return new Response(null, { status: 400 }); }
  if (data?.app !== "NetCompass" || !Array.isArray(data.reports)) return new Response(null, { status: 400 });
  const key = `report:${new Date().toISOString()}:${crypto.randomUUID()}`;
  await env.REPORTS.put(key, JSON.stringify(data), { expirationTtl: 60 * 60 * 24 * 90 });
  return new Response(null, { status: 204 });
}
